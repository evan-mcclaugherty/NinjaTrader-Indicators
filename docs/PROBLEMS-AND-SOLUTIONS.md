# Problems encountered, and how they were solved

Each entry has three parts: what was seen, the actual cause, and the fix. The sources are the changelogs in the file headers, comments in the code, and the development notes kept during the work. Version numbers refer to the indicator named in the heading.

## The NinjaScript platform

### NinjaTrader appended a second generated-code region
- **Seen.** After a new or rewritten indicator was saved, NinjaTrader added a second `#region NinjaScript generated code` to the file. The duplicate members broke the compile, and because every file compiles into one assembly, no indicator on the machine could be updated: `NinjaTrader.Custom.dll` simply stopped changing.
- **Cause.** Two separate causes looked the same:
  - **A region written by hand**, or copied over in a full-file rewrite. NinjaTrader generates the region only when it is absent, and it never removes a copy.
  - **LF line endings.** In a file saved with LF endings NinjaTrader doesn't recognize its own region and appends another one, byte-for-byte identical except for the line endings. This was confirmed on 2026-10-19 (converting the file to CRLF stopped it at once) and happened again on 2026-11-06 with `VolWLinRegBandsMini`.
- **Fix.** The region is never written, edited or carried over. Every saved file is normalized to CRLF and checked for exactly one region. If duplicates appear, every copy is deleted and NinjaTrader regenerates one. This repository's `.gitattributes` keeps `*.cs` CRLF.

### Lines were missing after opening a workspace
- **Seen.** `VolWLinRegBandsV2` showed no lines after a saved workspace opened, until the chart's NinjaScript was reloaded by hand.
- **Cause.** v2.3.0 added one plot per visible line in `State.Configure`. A workspace restore brings back the saved plots as well, so `Values` was shorter than `Plots`, and the marker write on bar 0 went out of bounds. NinjaTrader logged "Index was outside the bounds of the array" in its log files and disabled the script.
- **Fix.** v2.3.2 indexes marker values from the end of `Values` and styles the restored plot slots to match their lines. `BreakevenArrows`, built later, adds all of its plots in `SetDefaults` and none in `Configure`.

### Did it compile, and which build is running?
- **Seen.** After a change, a chart behaved exactly as before, or a save seemed to do nothing.
- **Cause.** Three platform behaviors:
  - NinjaTrader writes no log line for a failed compile. The old assembly stays loaded, and the errors show only in the NinjaScript Editor.
  - Compiling on save happened reliably only while the NinjaScript Editor was open.
  - After a successful compile, a chart can keep running the previous build until its NinjaScript is reloaded.
- **Fix.** The compiled DLL's timestamp became the test of a compile, and [tools/nt_compile.ps1](../tools/nt_compile.ps1) automates it (F5 to the editor, wait for the DLL to change, reload the chart tabs). The newer indicators show their version in their description or status text, so a stale chart is visible.

## Rendering and threads

### Labels landed thousands of pixels off the panel
- **Seen.** `EvansSwingVolume` v2.1.x drew no labels at all. The leg lines and arrows were fine.
- **Cause.** The indicator adds a 1-tick series for Order Flow+ delta. Inside `OnRender`, `Bars` was that series (6.5 million ticks), not the chart's bars, so `Bars.GetHigh(barIndex)` returned a tick price and every label was placed far off the panel. The x positions came from `ChartBars` and were correct, which made the bug look like "no labels" rather than "wrong labels".
- **Fix.** v2.1.2 reads prices from `BarsArray[0]` on the render thread, and data-thread code stays gated on `BarsInProgress == 0`. The Stack and Strength indicators were written that way from the start.

### The chart froze when the length changed
- **Seen.** Typing a new length into `VolWLinRegBands`' on-chart box froze the chart while the series rebuilt.
- **Cause.** The rebuild ran on the UI thread, inside the box's handler, racing `OnBarUpdate` on the data thread.
- **Fix.** In V2 (Phase 2) the box only records the request. `TriggerCustomEvent` runs the rebuild on the data thread, and the next `OnBarUpdate` applies it if the event can't run. The rebuild also resets the drift baseline, so one change no longer triggered a second full rebuild on the next tick.

### Candle colors stopped 256 bars back
- **Seen.** V2 v2.5.0 colored only the most recent candles, and nothing at all when V2 ran on a different series than the visible candles.
- **Cause.** The colors used `BarBrushes`, which reach back only `MaximumBarsLookBack` bars (256 in V2, which keeps its marker plots short) and belong to V2's own input series.
- **Fix.** v2.5.1 paints the candles itself in `OnRender`, wick and body over NinjaTrader's candle, reading the chart style's outline and wick widths every frame so thicker settings don't show NinjaTrader's colors at the edges.

### NinjaTrader's text objects ignored the border width
- **Seen.** `EvansSwingVolume`'s label boxes kept a 1-pixel border, whatever width was set.
- **Cause.** `Draw.Text` ignores the outline stroke's width.
- **Fix.** v2.1.0 draws its labels in `OnRender`: DPI-scaled, white SemiBold text on a black box with a real border. Leg lines and arrows stayed drawing objects.

### The breakeven marker vanished behind Chart Trader's flag
- **Seen.** In a round trip of three contracts in and three out that netted exactly zero, the breakeven equaled the last entry price, and the white breakeven marker disappeared.
- **Cause.** Chart Trader paints its position and order flags on the price scale after every indicator, so no z-order (not even `int.MaxValue`) puts a marker in front of them.
- **Fix.** `BreakevenArrows` v1.3.0 detects when a Chart Trader flag or the last-price marker sits within a few pixels of one of its markers, and only then draws a short dash in the marker's color inside the panel at its right edge. Otherwise the chart looks as before.

### Typing a number opened NinjaTrader's instrument box
- **Seen.** In `EvansSwingVolumeStrength` v0.1.0, typing a strength into an on-chart box opened NinjaTrader's instrument selector. Selecting text worked; typing didn't.
- **Cause.** NinjaTrader takes digits and letters typed anywhere on a chart as the start of an instrument change, even while a `TextBox` has keyboard focus.
- **Fix.** v0.2.0 hooks `ComponentDispatcher.ThreadFilterMessage`. While a box holds the keyboard and no Ctrl or Alt is down, it takes `WM_KEYDOWN`, `WM_KEYUP` and `WM_CHAR` before WPF routes them, and edits the box by hand (digits, backspace, arrows, Enter, Esc, Tab, Up/Down to step).

### A removed indicator left its card frozen on the chart
- **Seen.** After `RedNewsLines` was removed or reloaded, its news card could stay on the chart, frozen.
- **Cause.** Cleanup went through the chart, which can already be detached by the time the indicator terminates.
- **Fix.** v2.2.1 removes the card from the exact collection it was added to, and a new instance sweeps any of its own tagged leftovers.

## The regression engine

### The lines drifted during a long session
- **Seen.** `VolWLinRegBands`' lines crept slowly in one direction over a long session and jumped back when the chart was reloaded.
- **Cause.** Two causes, both documented in v1's comments:
  - **Floating-point loss.** The rolling sums cover thousands of bars, and each tick nudges them by a tiny price change. Adding a small number into a large one loses precision every time, and over a long session the loss compounds into a visible, one-directional drift.
  - **Skipped bars.** The slide-by-one update assumes the chart advanced exactly one bar. That breaks when the indicator is suspended on an inactive tab, or a bar has no price change under `OnPriceChange`, and the sums are then silently wrong until the next full rebuild.
- **Fix.** v1 rebuilds at every session boundary and on any non-contiguous advance, and backfills skipped bars. V2 replaced the approach: sums centered on an anchor (small numbers keep their precision), O(1) adds and removes at both ends, a rebuild after 250,000 operations or any jump over 256 bars, and a check against a brute-force fit (maximum error about 1e-11 points).

### Lines jumped every few seconds in Sessions mode
- **Seen.** A report of large, repeated line jumps every few seconds, only with the length set in sessions.
- **Cause.** Under `OnPriceChange`, `OnBarUpdate` runs on every tick. A burst of ticks inside one forming bar could record the same session start more than once. That made the bars-per-session estimate unstable, and each change retriggered a full rebuild with a materially different window, moving every drawn line at once.
- **Fix.** A session transition is evaluated only on the first tick of a bar. V2 later pre-scans all sessions once at `DataLoaded`, so Sessions mode uses one stable length over all history.

### "The lines moved overnight"
- **Seen.** The developer reported that V2's lines had shifted overnight.
- **Cause.** With No Look-Ahead off, each new day or reload could recompute all of history with a newly converted window length. A first theory, that a forming bar on a higher-timeframe input was repainting, turned out wrong: with V2 on the chart's own series and No Look-Ahead on, the Data Box values at the old fill bars matched exactly.
- **Fix.** No Look-Ahead became the default for new instances in v2.5.1 and stopped being a setting in v2.19.0. Lines never move once drawn.

### A hidden child indicator never calculated
- **Seen.** `VolWLinRegBandsDetrended` first hosted a `VolWLinRegBandsFeed` instance as a hidden child to get the regression. The child's `OnBarUpdate` never fired, confirmed by diagnostic logging in two different hosting attempts (the detrended panel, and a strategy stage).
- **Cause.** The detrended panel depended on NinjaScript's engine calling a second, headless indicator's `OnBarUpdate`, and that didn't happen in either context.
- **Fix.** The algorithm was ported into `RegressionCalculator`, a plain C# class with no NinjaScript lifecycle. The host calls `Update(...)` from its own `OnBarUpdate` and reads the results through the same accessor names the Feed has, so callers barely changed.

### The candle colors depended on the weekday
- **Seen.** First, in V2 v2.15.0, candles between the drawn 1σ and 2σ lines showed full red. Later, the whole color scale, including every historical candle, depended on which weekday the chart had been loaded.
- **Cause.** The coloring regression's length was in calendar days. Early in the week, five calendar days back reached only Sunday's open, so the window was about 25% shorter with a smaller σ. On a Monday, three days back reached only Friday.
- **Fix.** v2.15.1 and v2.15.2 used one bar count from the newest bar, independent of the drawn regression's settings. v2.19.0 measures the length in sessions (average bars per session × N), so it no longer depends on the calendar.

## Indicator behavior

### One chart's news filter overwrote every chart's news
- **Seen.** With `RedNewsLines` on several charts, the news shown depended on which chart had fetched last. The "Refresh (minutes)" setting did nothing: the feed was fetched once a day.
- **Cause.** Every instance fetched the calendar filtered by its own country setting and wrote the result into one shared list. The refresh setting was never read.
- **Fix.** v2.0.0 keeps one shared cache of the whole week, unfiltered, and each chart filters it with its own settings. The refresh runs on a 1-second timer. v2.5.0 lets only one chart fetch at all (§9 of [ARCHITECTURE.md](ARCHITECTURE.md)).

### ADP matched the payrolls rule
- **Seen.** "ADP Non-Farm Employment Change" would have been flagged as a restricted release.
- **Cause.** Restricted events match by title, and "Non-Farm Employment Change" is part of both titles.
- **Fix.** v2.3.0 supports `!` exclusions in the list, and the default (including charts saved with the old default) gains `!ADP`. Restricted matching also uses the chart's country filter (USD when empty), so foreign CPI is never flagged.

## Research and process

### Labels that didn't help
- **Seen.** `EvansSwingVolumeStrength` went through five label designs in one day: ratios and words; push/pullback percentages; plus/minus percentages; "this leg as a share of the last"; effort versus result ("easy" / "hard"). The developer: "not really getting anything or learning anything from the text boxes", while the lines "look great".
- **Cause.** Comparing a leg with the leg before it compares unlike things (an 8-bar bounce against a 56-bar drift), and none of the numbers had been shown to carry information.
- **Fix.** v0.7.0 removed the labels with all of their machinery. What stayed is the lines, the delta divergence arrows (v0.8.0) and an optional "% buying / selling". The lesson, written into the development notes: test whether a number means something before designing how to show it.

### Do the lines predict anything?
- **Question.** The developer trades from V2's lines, so several rules about them were backtested in Python on a year of recorded MES 5- and 15-minute bars, each against a placebo (the same rule on random or shifted levels).
- **Result.** Line-touch rules were at chance. A with-trend rule did a little better, but lines shifted by a quarter or half of their spacing did as well, so the effect was generic continuation, not the lines. The candle-color research found the same: descriptive, not predictive. One idea, fading a 2–3 ATR overshoot beyond a swing pivot, beat its placebo and survived costs in-sample. `SwingFadeBands` put it on the chart so the chart and the backtest could be checked against each other.
- **Outcome.** The developer dropped the fade as a strategy in November. A December check on earlier and later data found that it failed out of sample: it had been fitted to one year. `SwingFadeBands` remains a lines-only chart study, and V2 remains a map, not a signal.

### A scripted edit emptied an indicator file
- **Seen.** On 2026-10-19 an indicator file (`VolWLinRegStack.cs`, since retired) was suddenly empty. NinjaTrader compiles on save, so a blank file can drop an indicator from the charts.
- **Cause.** A PowerShell read-modify-write script failed on its first line, kept running (Windows PowerShell continues after most errors), and wrote its empty variable over the file.
- **Fix.** The file was recovered from Claude Code's file history. From then on, code changes go through the editor tools. Any scripted splice must stop on the first error, check the length before writing, and back up first.
