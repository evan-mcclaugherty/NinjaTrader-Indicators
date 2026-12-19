# History

How the suite grew from February to November 2026, and why each indicator changed the way it did.

**Where the dates come from.** Each row names its source:

- **Changelog**: the version history in an indicator's header comment. Many entries carry dates.
- **Template**: NinjaTrader keeps an indicator's saved default settings in `templates\Indicator\<name>\`. The folder's creation date shows the indicator existed and was in use by that day.
- **File date**: the `.cs` file's last-modified date, i.e. its last change, not its first.
- **Notes**: the development notes kept with Claude Code during the work (not published).

All dates are 2026.

---

## Timeline

### First tools (February – July)

| Date | What happened | Source |
|---|---|---|
| Feb 7 | `VolWLinRegBands` (v1) already has a saved default template. The regression bands are the oldest indicator in the suite. | Template |
| Feb 8 – 11 | A restyled bar timer (`EvansBarTimer`, not included), a P&L tracker (`TradePnLTracker`) and `QuickPriceAlert`. | Template |
| Mar 11 | `RedNewsLines` v1. Until its redesign in October it showed the news in a panel and in labels at the bottom of the chart. | Template; the v2.1.0 changelog entry ("Cards … replace the news panel and bottom labels") |
| Mar 27 | `SessionBreaks`. | Template, file date |
| Mar 30 – Apr 20 | Four indicators: `EvansATRBarColor`, `EvansBox3D`, `EvansPriceActionColor` (Apr 19), `EvansEmaPointBands`. Only `EvansPriceActionColor` is still in the suite. | Template |
| Apr 29 | `EvansFloatingBody`. | Template, file date (Apr 30) |
| May 19 | `EvanVolumeClassifier`. | Template, file date |
| Jun 24 – 26 | `EvansConfluencePanel` (later retired) and `VolHeatmapBands`. | Template |
| Jul 3 | `EvansBarStopEntry`. | Template, file date |
| Jul 17 | v1's defaults were set to the developer's saved template, "so the exported indicator ships pre-configured". | Code comment in `VolWLinRegBands.cs` |

### The regression lines for a strategy (August)

| Date | What happened | Source |
|---|---|---|
| Aug 4 | `VolWLinRegBandsFeed`: a copy of v1 with public accessors, so a strategy could read the same lines as the chart. | File date, its `Description` |
| Aug 13 | Hosting the Feed as a hidden child indicator never ran its `OnBarUpdate` (two hosting attempts, confirmed with diagnostic logging). The algorithm moved into a plain class, `RegressionCalculator`, and the first indicator built on it was `VolWLinRegBandsDetrended`. | File date, template, `VolWLinRegBandsDetrended.cs` header |
| Aug 31 | Last change to `VolWLinRegBandsDetrended`. | File date |

### The V2 rewrite and the busy weeks (October)

| Date | What happened | Source |
|---|---|---|
| Oct 16 | `VolWLinRegBandsV2` v2.0.0: an audit-driven rewrite of v1 in five phases, each approved before the next. v1 stays installed, unchanged. | Changelog, template, notes |
| Oct 16 – 19 | v2.1 – v2.3.2: price labels, then a native price-scale marker for every visible line (text labels removed), then the workspace-restore fix. | Changelog, notes |
| Oct 19 | A companion, `VolWLinRegStack`, went through many designs in one day (an EMA-stack strip in its own panel, swing structure, a channel stack, finally candle coloring) and was deleted. Its last idea became V2's candle colors in v2.5.0. The v2.5.1 audit checked the engine against a brute-force fit and made No Look-Ahead the default. | Notes, changelog |
| Oct 21 | V2 v2.6.0 (context colors). `VwlrbLineRecorder` and a Python line study; the first study was stopped the same day. The `RedNewsLines` redesign: v2.0.0 (data layer) to v2.4.0. | Notes, file dates of the recorder and of a v2.4.0 backup |
| Oct 22 | `BreakevenArrows` v1.0.0 replaces `TradePnLTracker`, which is deleted. V2 v2.6.1. | Notes, template |
| Oct 23 | V2 v2.7.0 – v2.16.1 in one day: gradient, regime and five regime refinements, regime only, a plain gradient from a hidden regression, then the regime removed entirely. `BreakevenArrows` v1.1.0 moves to native price markers. | Notes, changelog |
| Oct 24 – 29 | V2 v2.17 line families (a v2.17.2 backup is dated Oct 24), v2.18 line recording and read-only helpers for other scripts, v2.19.0 audit (No Look-Ahead always on, Ctrl+click line alerts, settings regrouped by use, render performance). `BreakevenArrows` v1.3.0. `RedNewsLines` v2.5.0 (one fetcher for all charts) by Oct 28. | Changelog, notes, backup and file dates |
| Oct 30 | Eight backtests in one day (see [Research](#research-that-changed-the-indicators)). `SwingFadeBands` v1.0.0 and `EvansTimeBand`. | Notes, changelog, file date |
| Oct 31 | `EsDailyBrief` v1.0.0. | Notes |

### Volume by leg (November)

| Date | What happened | Source |
|---|---|---|
| Nov 2 | `SwingFadeBands` v2.0.0: trades, entries and the readout removed; the ledges are the whole indicator. | Changelog |
| Nov 5 | V2 v2.20.0, its last version. | File date |
| Nov 6 | `EvansSwingVolume` v1.0.0 to v2.1.2 in one day. `VolWLinRegBandsMini` v1.0.0. `EsDailyBrief` v1.1.1. V2 taken off the charts (it was back on the MES 5-minute chart by Dec 8). | Changelogs, notes |
| Nov 8 – 10 | `EvansSwingVolumeStack` v0.1.0 to v0.4.3, in four phases. | Changelog |
| Nov 13 – 17 | `EvansSwingVolumeStrength` v0.1.0 to v0.8.0. This is the last indicator change in this repository; development moved on to the copy trader (separate repository). | Changelog |

---

## The regression bands

**v1 (`VolWLinRegBands`)** was the first and longest-lived indicator: a regression over calendar days, sessions or bars, optionally volume weighted, with whole-σ bands, fractional lines, midpoints, an on-chart length box and triple-click highlighting. It stays installed beside V2, unchanged.

**August: lines for a strategy.** `VolWLinRegBandsFeed` exposed v1's values through public methods. Running it as a hidden child failed, so `RegressionCalculator` carried the same algorithm as a plain class, and `VolWLinRegBandsDetrended` used it to draw price minus the regression in its own panel.

**October: V2.** An audit of v1 found the problems that V2's five phases fixed (details in [ARCHITECTURE.md](ARCHITECTURE.md) §3 – §4 and [PROBLEMS-AND-SOLUTIONS.md](PROBLEMS-AND-SOLUTIONS.md#the-regression-engine)):

| Phase | What it fixed or added |
|---|---|
| 1 Core engine and rendering | One O(1) engine for history, ticks and rebuilds; anchor-centered sums; the forming bar reconciled to its final volume; one path geometry per line |
| 2 Length box and threading | Length changes applied on the data thread (v1's UI-thread rebuild froze the chart); full keyboard handling in the box |
| 3 Highlighting and labels | One line table for drawing, hit-testing and highlights (v1 kept three copies) |
| 4 Fills, projection, alerts | Zone fills, forward projection, band-cross alerts |
| 5 Final review | Alerts kept running on inactive tabs; `GetBand()` returns NaN with no valid value |

After v2.0.0, V2's 33 later changelog entries fall into three arcs:

1. **Price markers (v2.1 – v2.3.2).** Text labels at the right edge were tried, then replaced by NinjaTrader's own price-scale markers, one per visible line, painted from plots that never draw.
2. **Candle colors (v2.5 – v2.16).** EMA count → context (trend, pullback, range, reversal from an EMA ladder) → gradient → regime, refined five times in one day (turns and ranges, the post-spike pause, slow flips, strict spikes, shock bars) → regime only → a plain gradient from a hidden regression → regime removed. Each version was reviewed on the chart. The research behind the last step found that the color rules described the market but didn't predict it, so the simplest honest picture won: where each price sits against a hidden regression.
3. **Lines and settings (v2.17 – v2.20).** Line families in fourths and thirds (and both at once), line recording for research, helpers for other scripts on the chart, an audit that made No Look-Ahead permanent and replaced fixed alerts with Ctrl+click alerts on any line, and a one-bar extension at each line's angle.

**November: Mini.** `VolWLinRegBandsMini` copied V2's engine and kept only what a 5-minute chart needed: an N-bar volume-weighted regression, ±1/2/3σ and optional ATR bands.

## Volume by leg

The swing-volume indicators were built in under two weeks, each version reviewed by the developer on live sessions:

| Indicator | Versions | What changed |
|---|---|---|
| `EvansSwingVolume` | v1.0.0 – v2.1.2, all on Nov 6 | Started as its own panel (volume bars, push lines, leg tags); gained effort-vs-result marks and plain-word labels; v2.0.0 became an overlay only; v2.1.0 drew its own labels in `OnRender`; v2.1.2 fixed labels drawn off the panel (`Bars` was the 1-tick series on the render thread) |
| `EvansSwingVolumeStack` | v0.1.0 – v0.4.3, Nov 8 – 10 | The same reading on the chart, 15- and 45-minute series at once: three layers of leg lines, per-timeframe verdicts, delta divergence arrows, an optional readout |
| `EvansSwingVolumeStrength` | v0.1.0 – v0.8.0, Nov 13 – 17 | Four pivot strengths on the chart's own bars with on-chart input boxes. Five label designs on Nov 13 (v0.2 – v0.6), then all labels removed (v0.7.0) because they didn't help; delta arrows per layer (v0.8.0) |

## News

`RedNewsLines` v1 showed Forex Factory news in a panel and labels. The v2 redesign (Oct 21) ran in four phases: a shared data layer with restricted-event matching; cards at the top center of the chart with a morning brief; sounds and alerts from one chart, with holidays and options expiry moved into the brief; and a final review (the ADP exclusion, on-disk calendar cache, fetch backoff). Fixes from use followed: a frozen card after removal (v2.2.1), a sound picker NinjaTrader's grid could show (v2.3.2), a question card for red-news titles it hadn't seen before (v2.4.0), and one fetching chart for all charts (v2.5.0).

`EsDailyBrief` (Oct 31 – Nov 6) put a pre-market brief, written each weekday morning by a scheduled AI agent into a private repository, on the chart. The writer was paused in December; the indicator keeps showing its last cached brief.

## Breakeven

`TradePnLTracker` (February) did more than was used: only its breakeven arrow mattered. `BreakevenArrows` replaced it on Oct 22 with the whole trade's breakeven (every scale-in and partial exit), then native price-scale markers (v1.1.0), profit targets (v1.2), restart-safe saving, a z-order above V2's markers (v1.2.2), and a short dash in the panel when Chart Trader's own flag covers the marker (v1.3.0).

## Research that changed the indicators

Several ideas were tested in Python on recorded bars, always against a placebo, before or after they reached the chart (results are research findings, not trading results):

- **Line-touch rules (Oct 30).** Six rules on V2's lines performed at chance against shifted lines. The lines stayed a map, not a signal.
- **Candle-color rules (Oct 23).** The rule-based colors described the market but didn't predict the next bars, which led to V2's plain gradient (v2.15) and the removal of the regime coloring (v2.16).
- **Swing-overshoot fade (Oct 30).** It beat its placebo in-sample, so `SwingFadeBands` put it on the chart to check the chart against the backtest. The idea was dropped on Nov 6, and a December out-of-sample check showed it had been fitted to one year. The indicator remains a lines-only study.
- **Line study (Oct 21).** `VwlrbLineRecorder` exports V2's lines as of each bar for a Python study in the separate **PriceActionBarReader** repository.

## Retired along the way

| Name | What became of it | Source |
|---|---|---|
| `EvansATRBarColor`, `EvansBox3D`, `EvansEmaPointBands`, `EvansConfluencePanel` | Retired. Their source files no longer exist; only their saved settings templates show they were built | Templates |
| `TradePnLTracker` | Replaced by `BreakevenArrows`, deleted Oct 22 | Notes |
| `VolWLinRegStack` | Deleted Oct 19; its candle coloring moved into V2 v2.5.0 | Notes, V2 changelog |
| V2 v2.4.0 (a registry sharing V2's lines with other indicators) | Reverted; v2.5.0 was built on v2.3.2 | V2 changelog |
| V2's fills, fixed σ alerts and the No Look-Ahead setting | Removed in the v2.19.0 audit (fills unused; alerts redone; the lines never move) | V2 changelog |
