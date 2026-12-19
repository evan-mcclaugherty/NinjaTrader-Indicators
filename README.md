# NinjaTrader 8 Indicators

**A suite of custom NinjaScript indicators for NinjaTrader 8, built in 2026 for one discretionary trader's E-mini and Micro E-mini S&P 500 (ES / MES) charts.** At the center is a volume-weighted linear regression with standard-deviation bands, which went through a full rewrite and four spin-offs. Around it are swing-by-swing volume readers, bar and price-action views, news and session awareness, and two small trading aids. 18 of the 21 indicators draw their own graphics with Direct2D (SharpDX) in `OnRender`, rather than only NinjaTrader's plots and drawing objects.

![A 60-minute MES chart with the volume-weighted regression channel: the regression line, its standard-deviation bands and dotted fractional lines, the price labels on the right axis, and RedNewsLines' restricted-news panel at the top](docs/images/regression-bands-news.png)
<sub>The regression bands and RedNewsLines' news panel on a 60-minute MES chart. The account number in Chart Trader is made up.</sub>

The most interesting part is the regression rewrite: how a working indicator was audited, rebuilt in five phases around one O(1) engine, and then verified against a brute-force fit. Start with **[docs/ARCHITECTURE.md](docs/ARCHITECTURE.md)**, then **[docs/HISTORY.md](docs/HISTORY.md)**.

> **A display project.** This repository shows the design, the code and how it evolved. These are the files that compiled and ran inside NinjaTrader 8 on the developer's machine (the few edits made for publishing are listed below), but this is not a product, it is not packaged for installation, and nothing here is financial advice. It is not affiliated with or endorsed by NinjaTrader, LLC, Forex Factory, CME Group, or any proprietary trading firm.

| | |
|---|---|
| NinjaScript (C#) | 28,854 lines in 23 files: 21 indicators, one shared regression class and one enum file |
| Written vs generated | 27,678 lines written; 1,176 lines are the wrapper regions NinjaTrader generates on compile |
| Largest indicator | `VolWLinRegBandsV2`: 3,699 lines at v2.20.0, with a 38-entry changelog in its header |
| Built | February – November 2026 (file dates, template dates and the changelogs in the files) |
| Tooling | a 40-line PowerShell compile helper ([tools/nt_compile.ps1](tools/nt_compile.ps1)) |

---

## Screenshots

![EvansSwingVolume on a 5-minute MES chart: each leg between swing pivots drawn as a line, with a box naming its direction, whether its volume is gaining or fading, the volume ratio and an effort-versus-result mark such as ABSORB or CLIMAX](docs/images/swing-volume.png)
<sub>EvansSwingVolume: each leg between swing pivots, read in plain words (direction, volume gaining or fading, the ratio, and ABSORB or CLIMAX).</sub>

![VolHeatmapBands on a 5-minute MES chart: two horizontal bands across the overnight and day session where volume at price crossed the threshold, yellow for the lighter one and red for the heavier](docs/images/heatmap-bands.png)
<sub>VolHeatmapBands: only the price bands where volume crossed the threshold are drawn, yellow to red as volume grows.</sub>

![EvansPriceActionColor on a 5-minute MES chart: candles in light and dark shades of green and red by body size, with inside-bar labels ib, ii and ioi under the bars](docs/images/price-action-color.png)
<sub>EvansPriceActionColor: candles shaded by body-to-range ratio, with inside-bar chains (ib, ii) and ioi labelled.</sub>

## What it does

Every indicator is a chart study. Only one of them places orders, and only after the trader arms it (`EvansBarStopEntry`); one reads the account's fills (`BreakevenArrows`). Line counts include NinjaTrader's generated region (56 lines in each indicator file).

| Family | Indicator | What it shows | Why it exists | Lines |
|---|---|---|---|---:|
| Regression bands | `VolWLinRegBands` | A linear regression over a lookback in calendar days, sessions or bars, optionally volume weighted, with σ bands, fractional lines (1/2 … 7/8) and midpoints. On-chart length box; triple-click highlights a line. | The original version. It stays installed, unchanged, next to the rewrite. | 2,460 |
| | `VolWLinRegBandsV2` | The rewrite: one sliding regression engine, causal windows (a line never moves once drawn), line families in fourths and thirds, a native price-scale marker per line, Ctrl+click line alerts, and candles colored price by price from a hidden short regression. | The developer's main trading map. v1's lines drifted over long sessions, could shift on reload, and its length box froze the chart. | 3,699 |
| | `VolWLinRegBandsMini` | The V2 engine cut down for fast charts: an N-bar volume-weighted regression, ±1/2/3σ each switchable, optional ATR bands. | A light version of V2 for a 5-minute chart. | 1,440 |
| | `VolWLinRegBandsDetrended` | Its own panel: candles minus the regression, so the regression is a flat zero line with the same band grid. Optional Heikin-Ashi or finer display bars. | To see how price behaves inside the channel with the trend's slope removed. | 1,529 |
| | `VolWLinRegBandsFeed` | A copy of v1 with public accessors (`GetRegressionValue`, `GetStdDevValue`, `GetBandValue`). | So a strategy could read exactly the lines on the chart. | 2,455 |
| | `RegressionCalculator` | Not an indicator: a plain C# class with the same algorithm, driven from its host's `OnBarUpdate`. | Hosting the Feed as a hidden child indicator never ran its `OnBarUpdate`. | 591 |
| Volume | `EvansSwingVolume` | Legs between confirmed swing pivots, with each leg's volume normalized by time of day. Leg lines, plain-word labels ("DIP weak"), effort-vs-result marks (CLIMAX, ABSORB, VACUUM, DRIVE), optional delta divergence arrows. | "Is there volume behind this push?" Plain volume bars are hard to read leg by leg. | 1,369 |
| | `EvansSwingVolumeStack` | The same reading on three timeframes at once (the chart plus real 15- and 45-minute series), nested lines and stacked label boxes. | The developer compared the indicator on three chart timeframes and wanted the three stories on one chart. | 2,353 |
| | `EvansSwingVolumeStrength` | Four pivot strengths on the chart's own bars, with on-chart boxes that change the strengths live, and delta divergence arrows per layer. | The same nesting without extra data series, tuned on the chart instead of in a dialog. | 2,189 |
| | `EvanVolumeClassifier` | A panel strip in which each bar's volume is a percentile of the same time slot in earlier sessions; height and opacity both show the percentile. | It compares a bar's volume only with the same time of day, with no hardcoded session hours. | 564 |
| | `VolHeatmapBands` (+ enums) | A volume-at-price heatmap drawn as discrete bricks above a volume threshold, per session, bar block, week or month, or as one composite. | So only the busy price bands stand out, instead of a gradient over the whole range. | 727 + 26 |
| Bars and price action | `EvansPriceActionColor` | Bars colored by body-to-range ratio (halves, thirds or fourths), an ATR-sized body outline, three-bar gaps that shrink as price fills them, inside-bar chains (ii, iii) and ioi labels. | Bar strength and gaps at a glance. | 873 |
| | `EvansFloatingBody` | Replaces the candles: each body spans a fixed middle band of the bar's range (25–75% or 33–67%), with wicks to the real high and low; optional 25/50/75% marks, a current-price line and extension lines. | A different way to read a bar: its range in fixed fractions instead of open-to-close. | 672 |
| | `EvansTimeBand` | A "]" bracket beside each bar marking the price range where the bar spent X% of its time, sampled from a hidden N-second series. | Where price actually spent its time inside the bar, not just its extremes. | 494 |
| Research studies | `VwlrbLineRecorder` | Exports bars with V2's regression and σ as of each bar to CSV, and draws the channels and lines the study finds back on the chart. | Input for the Python line study in the separate **PriceActionBarReader** research repository. | 724 |
| | `SwingFadeBands` | ATR "ledges" beyond confirmed swing pivots, each ending when price reaches it. | The chart view of a backtested idea, built so the chart and the Python backtest could be checked against each other. | 404 |
| Trading aids | `EvansBarStopEntry` | Floating Buy Up / Sell Down arm buttons; when a bar closes in the armed direction with its close in the upper (or lower) part of its range, a stop-market entry goes in a tick beyond that bar's high (or low). | One-click arming of a bar-close breakout entry. | 755 |
| | `BreakevenArrows` | The whole trade's breakeven (every scale-in and partial exit) and evenly spaced profit targets, as native price-scale markers. Survives a NinjaTrader restart. | It replaced an earlier P&L tracker of which only the breakeven arrow was used. | 816 |
| Sessions, news and alerts | `SessionBreaks` | Session break lines and background shading, styled per weekday. | Day boundaries visible on intraday charts. | 613 |
| | `RedNewsLines` | Forex Factory high-impact news as cards at the top of the chart: a countdown and a no-trade window for restricted releases (FOMC, NFP, CPI …), calm cards for other red news, and a morning brief with holidays and options expiry. | The developer's funded accounts may not trade from a minute before to a minute after certain releases. | 2,084 |
| | `QuickPriceAlert` | Alt+click places an alert line; when price reaches it, a sound repeats until the alert is dismissed. | Fast alerts without opening a dialog. | 656 |
| | `EsDailyBrief` | A pre-market brief (JSON) fetched from a private GitHub repository: its levels and marks on the price panel and the brief as a scrolling text panel. | A scheduled AI agent wrote the brief each weekday morning; this put it on the chart. | 1,361 |

## How it works

Every indicator follows NinjaTrader's model: calculation on a data thread, drawing on the chart's UI thread.

```
 NinjaTrader 8 (one process; every .cs in bin\Custom compiles into NinjaTrader.Custom.dll)
 ───────────────────────────────────────────────────────────────────────────────────────
 market data ──▶ OnBarUpdate (data thread)  ──▶ arrays / Series / snapshots ──▶ OnRender (UI thread)
                 OnBarClose | OnPriceChange                                     SharpDX: lines, candles,
                 | OnEachTick, per indicator                                    labels, price markers
 mouse, keys, on-chart boxes ──TriggerCustomEvent──▶ data thread  (V2 length box, price markers)
 DispatcherTimer ──▶ Task.Run(HttpClient) ──▶ lock / Dispatcher ──▶ news cards, brief panel

 How the regression family is related:
   VolWLinRegBands (v1) ──copy──▶ VolWLinRegBandsFeed ──▶ a strategy (not in this repository)
        │ algorithm ported
        ▼
   RegressionCalculator ──▶ VolWLinRegBandsDetrended
   VolWLinRegBandsV2 ──engine copied──▶ VolWLinRegBandsMini
        └── hosted as a child ──▶ VwlrbLineRecorder ──▶ LineStudy\*.csv ──▶ Python study (PriceActionBarReader)
```

The decisions that carry most of the weight:

1. **Draw with Direct2D, and cache what you draw.** One path geometry per line, gradient brushes cached per candle, resources released when the render target changes. NinjaTrader's bar brushes and drawing objects couldn't do per-price candle colors or thick label borders.
2. **One regression engine with O(1) updates.** Centered sums, adding and removing bars at both ends of the window, periodic re-anchoring, and a check against a brute-force least-squares fit (maximum error about 1e-11 points).
3. **Lines never move once drawn.** Each bar's window is sized from the data up to that bar, so a reload or a new day can't redraw history.
4. **The data thread owns the state.** UI input is handed over with `TriggerCustomEvent`, web fetches run on the thread pool, and results come back through a lock or the chart's dispatcher.
5. **Leave NinjaTrader's generated code alone.** The compiler owns the wrapper region; retired inputs stay as hidden properties so the generated signatures keep compiling, and the files stay CRLF.

Details, alternatives and code excerpts: **[docs/ARCHITECTURE.md](docs/ARCHITECTURE.md)**.

## Versions

| Line | Path | What drove each step |
|---|---|---|
| Regression bands | v1 → Feed + `RegressionCalculator` + Detrended → **V2** (v2.0 → v2.20) → Mini | v1's drift and threading problems; a strategy that needed the same lines; a fast-chart variant |
| V2 candle colors | EMA count → context → gradient → regime → **gradient from a hidden regression** | Each version was tested on the chart, and the colors described but didn't predict |
| Swing volume | own panel (v1) → overlay (v2) → **Stack** (three timeframes) → **Strength** (four pivot strengths) | The developer's reviews of each version on live sessions |
| News | RedNewsLines v1 (a news panel and chart labels) → **v2** (cards, restricted events, one fetcher) | A redesign in four phases, then fixes from use |
| Breakeven | a P&L tracker → **BreakevenArrows** (markers, restart-safe) | Only the breakeven arrow was used |

→ **[docs/HISTORY.md](docs/HISTORY.md)**

## Problems worth reading about

- **NinjaTrader kept appending a second copy of its own generated code**, and the whole assembly stopped compiling. The cause was line endings. → [details](docs/PROBLEMS-AND-SOLUTIONS.md#ninjatrader-appended-a-second-generated-code-region)
- **Labels drawn thousands of pixels off the chart**: inside `OnRender`, `Bars` was the 1-tick series. → [details](docs/PROBLEMS-AND-SOLUTIONS.md#labels-landed-thousands-of-pixels-off-the-panel)
- **Lines that drifted during a long session** and jumped back on reload. → [details](docs/PROBLEMS-AND-SOLUTIONS.md#the-lines-drifted-during-a-long-session)
- **A child indicator whose `OnBarUpdate` never ran**, so the algorithm moved into a plain class. → [details](docs/PROBLEMS-AND-SOLUTIONS.md#a-hidden-child-indicator-never-calculated)
- **The candle colors depended on the weekday the chart was loaded.** → [details](docs/PROBLEMS-AND-SOLUTIONS.md#the-candle-colors-depended-on-the-weekday)

→ **[docs/PROBLEMS-AND-SOLUTIONS.md](docs/PROBLEMS-AND-SOLUTIONS.md)**

## Repository layout

```
Indicators/EvansIndicators/   the 23 NinjaScript files (NinjaTrader's bin\Custom\Indicators\EvansIndicators)
tools/nt_compile.ps1          sends F5 to the NinjaScript Editor and waits for the compiled DLL to change
docs/                         architecture, history, problems and solutions, data sources and files on disk
```

All indicators live in the namespace `NinjaTrader.NinjaScript.Indicators.Evan`. On the developer's machine they sat in `Documents\NinjaTrader 8\bin\Custom\Indicators\EvansIndicators\`, where NinjaTrader compiles them. The swing-volume delta features need NinjaTrader's Order Flow+ (`OrderFlowCumulativeDelta`).

## How it was built

This is a personal toolset, built for real use on the developer's own charts during the trading day. Development was AI-assisted. The developer owned the product:

- the goals of every indicator, the design and every trading decision;
- the reviews on the chart, usually with screenshots, after every version;
- the calls on what to keep, rewrite or delete (several indicators were retired, one of them on the day it was built).

[Claude Code](https://claude.com/claude-code) wrote most of the implementation and the changelogs in the file headers. Big jobs, like the V2 rewrite, were split into phases that the developer approved one at a time. NinjaTrader has no command-line compiler, so every version was compiled inside NinjaTrader itself and checked by the developer on live charts. Two habits came out of that:

- **The version is in the indicator's description and status text**, so a chart still running an old build is visible at a glance.
- **Ideas tested against a placebo.** Several ideas for colors and line rules were tested in Python on recorded bars against a placebo. The ones that didn't beat it were dropped, and the candle colors were kept as a description of the market, not a signal.

## What is not included

- **The copy trader** and its chart companions (an account button, alert cards, micro-contract trade flags) are in the separate **NinjaTrader-CopyTrader** repository.
- **The line study** (the Python that reads `VwlrbLineRecorder`'s CSV files, and that project's own chart scripts, which sit in NinjaTrader's `Indicators` folder outside `EvansIndicators`) is in the separate **PriceActionBarReader** research repository.
- **NinjaTrader's own code.** The stock `@*.cs` indicators are NinjaTrader's. `EvansBarTimer`, a restyled copy of the stock BarTimer, is left out for that reason, together with `FontChoice.cs`, an enum only it used. No third-party vendor add-ons are included.
- **Other NinjaScript folders**: a strategy stage that read `VolWLinRegBandsFeed` (named in `RegressionCalculator`'s comments) and two drawing tools.
- **Runtime files and data**: the saved trade file, news caches, the brief's token and cache, the CSV exports, and any market data (exchange data can't be redistributed). [docs/DATA.md](docs/DATA.md) lists what each indicator reads and writes.

**Edits made for publishing.** `EsDailyBrief`'s default GitHub owner is now `your-github-user`; a personal remark in one changelog comment was removed; and broken character encoding (garbled dashes, arrows and button glyphs) was repaired in `EvansBarStopEntry` and `VolWLinRegBandsDetrended`. Two comments in V2 that named a script from another project now describe it generically, and a few comments, one tooltip and the operand order of one comparison were reworded. No logic was changed.

## Related repositories

- **[PriceActionBarReader](https://github.com/evan-mcclaugherty/PriceActionBarReader)**: a price-action bar-reading indicator and a Python backtester. It is a separate repository because it is a research project with its own Python code, data formats and history; its recorder and label tool use `VolWLinRegBandsV2` from this repository.
- **[NinjaTrader-CopyTrader](https://github.com/evan-mcclaugherty/NinjaTrader-CopyTrader)**: the add-on that copies one leader account to the trader's other prop-firm accounts.

## License

Copyright © 2026 Evan McClaugherty. All rights reserved; published for viewing only. See [LICENSE](LICENSE). The code compiles against NinjaTrader's API but includes none of NinjaTrader's source.
