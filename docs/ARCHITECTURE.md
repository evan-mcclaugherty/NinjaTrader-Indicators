# Architecture

Each indicator is a NinjaScript class that NinjaTrader compiles, with every other `.cs` file under `bin\Custom`, into one assembly (`NinjaTrader.Custom.dll`). There is no build system of ours: NinjaTrader owns the compile, the lifecycle (`OnStateChange`), the threads and the saved settings. The decisions below are about working well inside that host.

```
 ┌───────────────────────────────── NinjaTrader 8 process ─────────────────────────────────┐
 │                                                                                          │
 │  OnStateChange: SetDefaults → Configure → DataLoaded → Historical → Realtime → Terminated │
 │                                                                                          │
 │  data thread                                     UI thread (WPF + Direct2D)              │
 │  ───────────                                     ──────────────────────────              │
 │  OnBarUpdate, per series (BarsInProgress)        OnRender(chartControl, chartScale)      │
 │    regression engine, swings, gaps, samples        SharpDX: geometries, gradient         │
 │    writes Series<double>, arrays, snapshots  ──▶   brushes, text layouts, price markers  │
 │                     ▲                            on-chart WPF: boxes, buttons, cards     │
 │                     └──── TriggerCustomEvent ◀── mouse, keys, length / strength boxes   │
 │                                                                                          │
 │  thread pool: Task.Run(HttpClient) ── lock / Dispatcher.InvokeAsync ──▶ cards, panels   │
 │  static fields: shared by every chart in the process (calendar, owners, dismissals)     │
 │  files under Documents\NinjaTrader 8\…: saved trade, news cache, CSV exports            │
 └──────────────────────────────────────────────────────────────────────────────────────────┘
```

Each section gives the decision, what else was possible, why this was chosen, and what it costs.

---

## 1. Draw with Direct2D in `OnRender`

**Decision.** 18 of the 21 indicators override `OnRender` and draw with SharpDX (NinjaTrader's Direct2D wrapper): lines, label boxes, candle bodies and gradients, brackets, arrows. NinjaTrader's plots are used only where a native price-scale marker is wanted (§9).

**Alternatives.** NinjaTrader's drawing objects (`Draw.Line`, `Draw.Text`, …), plots, and the per-bar `BarBrushes` / `BackBrushes`. Two indicators still use them where they are enough: `SessionBreaks` (vertical lines and background shading) and `EvansSwingVolume` (leg lines and arrows).

**Why.**
- **Drawing objects ignore what they were asked to draw.** `Draw.Text` ignores the outline width, so `EvansSwingVolume` v2.1.0 moved its labels into `OnRender` to get a real border (white bold text on a solid black box).
- **Bar brushes are one color per bar and only reach back `MaximumBarsLookBack` bars.** V2 colors each candle price by price from a regression; v2.5.0 tried `BarBrushes` and history stayed uncolored, so v2.5.1 paints the candles itself.
- **Thousands of objects per chart.** Regression bands with fractional lines are hundreds of lines across years of bars. As geometry they are one draw call per line.

```csharp
// VolWLinRegBandsV2: one geometry per line (split at NaN gaps) so dash patterns run continuously
// instead of restarting every bar.
private SharpDX.Direct2D1.PathGeometry BuildLineGeometry(SeriesBuffer buf, ChartScale chartScale, int first, int last, double mult)
{
    ...
    var p = new Vector2(xsCache[i - first], LineY(buf, chartScale, first, i, mult));
    if (!inFigure) { ... sink.BeginFigure(p, FigureBegin.Hollow); inFigure = true; }
    else           { sink.AddLine(p); anySegment = true; }
```

**Cost.** The indicator owns device resources, DPI scaling and hit-testing (V2 computes its own click targets with `GetBarIdxByX`). See §2.

## 2. Cache device resources; rebuild only what changed

**Decision.** V2 creates its brushes and stroke styles once, keeps them until `OnRenderTargetChanged`, and caches the expensive objects per bar.

**Alternative.** v1's approach: dispose and recreate every Direct2D resource on every frame, which is always correct and never fast.

```csharp
// VolWLinRegBands (v1), every frame:
// Dispose & recreate ALL DX resources every frame to guarantee correct render target
DisposeAllDxResources();
CreateDxBrushes();
CreateStrokeStyles();
```

**Why.** In V2's v2.19.0 audit the candle gradient was creating and destroying about two Direct2D objects per visible candle per frame, and the visible-line table was rebuilt every frame with about 50 allocations. A candle's gradient stops are fractions of its own high-low range, so they don't depend on the chart scale. Only the brush's start and end points move when the chart scrolls:

```csharp
// VolWLinRegBandsV2: candle brushes cached per bar, rebuilt only when that bar changes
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
```

**Cost.** A cache needs pruning (`PruneCandleBrushes` keeps it near the visible range) and must be released with the render target. Several indicators (the swing-volume pair, the Mini, `SwingFadeBands`) also dispose their Direct2D objects on the UI thread at `Terminated`, through the chart's dispatcher, so the release can't race a frame being drawn.

## 3. One regression engine, O(1) per tick

**Decision.** V2 has one sliding weighted least-squares engine (`RegressionWindow`) for live ticks, historical bars, backfill and full rebuilds. It keeps running sums for x and y around an anchor, and it can add or remove a bar at either end of the window in O(1).

**Alternatives.** Recompute each window from scratch (O(window) per bar, and v1's full-series rebuild was O(bars × window)), or v1's rolling sums, which were fast but drifted (see [PROBLEMS](PROBLEMS-AND-SOLUTIONS.md#the-lines-drifted-during-a-long-session)).

```csharp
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
    ...
    private double n, sx, sxx, sy, syy, sxy;
    private double sw, swx, swxx, swy, swyy, swxy;
```

The forming bar is handled explicitly: on each tick its old contribution is subtracted and the new one added, and when the next bar opens the forming bar is swapped for its final close and volume (volume-only ticks never call `OnBarUpdate` under `OnPriceChange`, which v1 missed). The standard deviation comes from the same sums, either plain or volume-weighted to match the weighted fit.

**Why.** V2 runs on 364-calendar-day windows of 5- and 15-minute bars, recalculating on every price change.

**Verified.** In v2.5.1 the engine was checked against a brute-force least-squares fit over 70,000 bars, with a drifting window, intrabar ticks and volume spikes: the maximum error was about 1e-11 points, for both the line and σ.

**Shared.** `VolWLinRegBandsMini` carries a copy of the engine (re-anchoring every 4,096 operations instead of 250,000). `RegressionCalculator` carries v1's algorithm as a plain class (§9).

## 4. Lines never move once drawn

**Decision.** Each bar's regression uses a window sized from the data up to that bar ("No Look-Ahead"). A drawn line is a record of what the indicator showed at that time.

**Alternative.** v1 converted the length (calendar days or sessions) to one bar count at the newest bar and applied it to all of history. That kept the lines smooth, but every reload or new day could recompute history with a different window, so it needed a "self-heal" rebuild whenever the conversion drifted by more than about 0.5%.

**Why.** The developer trades off where the lines were, and a line that shifts after the fact is worse than no line. Causal windows also make the recorded lines honest research data: `VwlrbLineRecorder` and V2's Record Lines export each bar's regression and σ as of that bar.

**History.** No Look-Ahead was an option in v2.0, became the default for new instances in v2.5.1, and stopped being a setting in v2.19.0. The self-heal rebuild was removed with it. The property itself survives, hidden, for the reason in §10.

**Cost.** Window lengths in calendar days change through the week (five days back on a Monday reaches into the weekend). V2's candle-color regression therefore switched to a length in sessions ([PROBLEMS](PROBLEMS-AND-SOLUTIONS.md#the-candle-colors-depended-on-the-weekday)).

## 5. Choosing `Calculate` per indicator

NinjaTrader calls `OnBarUpdate` on every tick, every price change, or once per closed bar. Each indicator picks the cheapest mode that is still right, and some force it in `Configure` so a user setting can't break them.

| Mode | Used by | Why |
|---|---|---|
| `OnBarClose`, forced | `SwingFadeBands`, `EvansTimeBand` | A state machine that mirrors a backtest must see each bar exactly once; samples must be counted once per interval |
| `OnBarClose` + a `DispatcherTimer` | `RedNewsLines` (1 s), `EsDailyBrief` (30 s) | Countdowns and refreshes run on the clock, so nothing depends on market ticks |
| `OnPriceChange` | the regression bands, the swing-volume family, `BreakevenArrows`, `EvansPriceActionColor`, `EvansFloatingBody` | The forming bar's line, live leg or marker should follow price |
| `OnBarClose` | `SessionBreaks`, `VolHeatmapBands`, `VwlrbLineRecorder` | Closed bars are enough for what they draw |
| `OnEachTick` | `QuickPriceAlert` | An alert must not miss a touch |
| either, by setting | `EvanVolumeClassifier` ("Calculate Intrabar"), `EvansBarStopEntry` | The code handles both |

```csharp
// SwingFadeBands, State.Configure
// The state machine must see each bar exactly once.
Calculate = Calculate.OnBarClose;

// EvansBarStopEntry: which index holds the just-closed bar depends on the Calculate mode
// OnBarClose → this update IS the closed bar (index 0);
// OnEachTick / OnPriceChange → evaluate once on the first tick of the next bar (index 1).
```

Intrabar modes need guards: v1 records a session start only on `IsFirstTickOfBar`, because a burst of ticks in one forming bar once appended duplicate session entries (see [PROBLEMS](PROBLEMS-AND-SOLUTIONS.md#lines-jumped-every-few-seconds-in-sessions-mode)).

## 6. Multiple data series

**Decision.** Indicators that need finer or coarser data add series in `Configure` and route every `OnBarUpdate` by `BarsInProgress`. On the render thread they read the chart's prices from `BarsArray[0]` explicitly.

| Indicator | Extra series | Purpose |
|---|---|---|
| `EvansSwingVolume` | 1 tick | Bid/ask cumulative delta from Order Flow+ (`OrderFlowCumulativeDelta`) |
| `EvansSwingVolumeStack` | 1 tick, then 15 and 45 minutes | Delta, plus real higher-timeframe pivots placed on the chart bar that made them |
| `EvansSwingVolumeStrength` | 1 tick (only when a delta feature is on) | Delta; the four layers use the chart's own bars |
| `EvansTimeBand` | N seconds | Where price was at each sample inside the bar |
| `VolWLinRegBandsDetrended` | optional finer bars | Draw finer candles while the regression stays on the primary series |

```csharp
// EvansSwingVolumeStack, State.Configure
// The 1-tick series comes first (BarsArray[1]) as Order Flow+'s cumulative delta expects; the
// middle and top timeframes follow.
if (UseDelta)
    AddDataSeries(BarsPeriodType.Tick, 1);
AddDataSeries(BarsPeriodType.Minute, MidMinutes);
AddDataSeries(BarsPeriodType.Minute, TopMinutes);
```

**Lesson built in.** `Bars` follows the last `BarsInProgress` context, and on the UI thread that can be the 1-tick series (6.5 million bars on that chart). `EvansSwingVolume` v2.1.2 placed every label at a tick price far off the panel until the renderer switched to `BarsArray[0]`:

```csharp
// On the render thread 'Bars' can point at the 1-tick delta series; the labels index the
// primary (chart) series, so read prices from it explicitly.
Bars primary = BarsArray != null && BarsArray.Length > 0 ? BarsArray[0] : null;
```

**Cost.** A 1-tick series over weeks of history is heavy, so the Strength indicator loads it only when a delta feature is switched on. The Stack keeps one cumulative delta that never resets and compares differences "since the pivot", so legs that cross a session boundary still work.

## 7. The data thread owns the state

**Decision.** Calculation state belongs to the data thread. The UI thread only records a request and asks NinjaTrader to run it there with `TriggerCustomEvent`. `OnRender` reads snapshots that the data thread swaps in whole.

**Alternative.** v1 rebuilt the whole series on the UI thread when the length box changed. That raced `OnBarUpdate` and froze the chart for the length of the rebuild.

```csharp
// VolWLinRegBandsV2
// UI thread: record the request and ask NinjaTrader to run it on the data thread.
// All calculation state is owned by the data thread — v1 mutated it from the UI
// thread, racing OnBarUpdate and freezing the chart during the rebuild.
private void RequestLength(int value)
{
    ...
    pendingLength = clamped;
    try { TriggerCustomEvent(o => ApplyPendingLength(), null); }
    catch (Exception ex) { /* Not fatal — OnBarUpdate applies it on the next tick. */ }
}

// Render buffers. Only the data thread writes; growth swaps in a new object so
// OnRender (UI thread) always works on a consistent snapshot.
private volatile SeriesBuffer buffer;
```

The same hand-off is used in the other direction by `BreakevenArrows`: it recomputes the trade in `OnRender` (so the markers react without waiting for a tick) and, when a price changed, writes the plot values through `TriggerCustomEvent`. The swing-volume indicators guard their shared structures with a lock and hand `OnRender` a snapshot of the labels (`EvansSwingVolume` swaps in a `volatile` array).

## 8. Web fetches off the UI thread

**Decision.** `RedNewsLines` and `EsDailyBrief` fetch on the thread pool with `HttpClient`, allow only one fetch at a time, and hand the result back under a lock (shared calendar) or through the chart's dispatcher (per-chart brief). A `DispatcherTimer` decides when to fetch, so nothing depends on market ticks.

```csharp
// RedNewsLines.EnsureFresh: cheap to call every second; at most one fetch runs at a time
if (System.Threading.Interlocked.CompareExchange(ref fetchInProgress, 1, 0) != 0)
    return;
...
System.Threading.Tasks.Task.Run(async () =>
{
    string json = await httpClient.GetStringAsync(FeedUrl).ConfigureAwait(false);
    List<NewsEvent> parsed = ParseFeed(json);
    if (parsed.Count > 0)
    {
        lock (lockObj) { allEvents = parsed; cachedWeekStart = weekStart; lastSuccessUtc = DateTime.UtcNow; }
        SaveDiskCache(weekStart, json);
    }
    ...
});
```

**Failure is visible, never silent.**
- The last good calendar (and the last good brief) is saved to disk, so a restart during an outage still shows this week's events, with an "out of date" card.
- Failed fetches back off to every 5 minutes after three tries, and the Output window gets one line on failure and one on recovery.
- The brief's GitHub token is read from a file the user provides, at fetch time. It never appears in the code or the settings.

```csharp
// EsDailyBrief.BeginFetch, on the thread pool
string token = File.ReadAllText(tokenPath, Encoding.UTF8).Trim();
...
req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
```

**Parsing without dependencies.** Both indicators parse their JSON with a small hand-written reader instead of `System.Text.Json`. In `RedNewsLines` a malformed entry is skipped instead of wiping the whole week.

## 9. How indicators share state

NinjaTrader gives indicators no shared service layer, so the suite uses five mechanisms, each for a specific job.

| Mechanism | Example | Used for |
|---|---|---|
| **Static fields, with an owner that renews a heartbeat** | `RedNewsLines` | One calendar per process: only one chart fetches, every chart reads it. A dismissed brief or a newly restricted event reaches every chart |
| **A plain class instead of a child indicator** | `RegressionCalculator` → `VolWLinRegBandsDetrended` | The same algorithm, driven from the host's own `OnBarUpdate` |
| **A child indicator through the generated factory, plus read-only helpers** | `VwlrbLineRecorder` hosts `VolWLinRegBandsV2(...)`; V2's `LRValue`, `GetBand`, `TryGetDrawnLine`, `VisibleLineMultipliers` | Reading exactly the lines that are drawn |
| **Files on disk** | `BreakevenArrows\trades.txt`, `RedNewsLines\calendar_cache.txt`, `LineStudy\*.csv` | Surviving a restart; handing data to Python |
| **Z-order** | `BreakevenArrows` at `int.MaxValue`, V2 one below, `VolHeatmapBands` at -1 (behind the bars) | Whose price markers sit in front |

```csharp
// RedNewsLines: the one chart that fetches is the first to ask, until it's removed or stops ticking for 10 s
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
```

**Why a heartbeat.** If the owning chart is closed or simply stops ticking, its claim expires after 10 seconds and the next chart takes over. Nothing depends on the old instance's cleanup having run.

**Restart-safe breakeven.** `BreakevenArrows` rebuilds the trade from the account's fills on each redraw and checks it against NinjaTrader's live position. After a restart the earlier fills may be gone, so each good result is saved (`account|instrument|side|qty|…|lastFillTicks`). On load it continues from the saved trade plus newer fills, but only when side and quantity match the live position; otherwise it falls back to the position's average price rather than show a wrong breakeven.

## 10. NinjaTrader's generated code and saved settings

NinjaTrader appends a `#region NinjaScript generated code. Neither change nor remove.` block to every indicator file. It holds the factory methods (`VolWLinRegBandsV2(...)`) that strategies, Market Analyzer columns and other indicators use. Its signatures come from the `[NinjaScriptProperty]` inputs. The files here keep that region exactly as NinjaTrader wrote it (56 lines in each indicator file).

**Decisions.**
- **Never write, edit or copy the region.** NinjaTrader generates it only when it is absent. A hand-written copy, or one carried over in a full-file rewrite, gave two regions and a failed compile.
- **Keep the files CRLF.** In a file with LF line endings NinjaTrader doesn't recognize its own region and appends another one ([PROBLEMS](PROBLEMS-AND-SOLUTIONS.md#ninjatrader-appended-a-second-generated-code-region)). The repository's `.gitattributes` keeps `*.cs` CRLF on checkout.
- **Retired inputs stay as hidden properties.** Removing a `[NinjaScriptProperty]` changes the generated signature and breaks every caller, so retired ones are kept but hidden:

```csharp
// VolWLinRegBandsV2
// Always true (forced in Configure). Hidden; kept only because it is part of the generated
// strategy / Market Analyzer signature below.
[NinjaScriptProperty]
[Browsable(false)]
public bool NoLookAhead { get; set; }

// RedNewsLines
// Retired with the old news panel (v2.0.0 Phase 2). Kept hidden only because they are
// part of NinjaTrader's generated method signature.
[NinjaScriptProperty][Browsable(false)]
public bool ShowPanel { get; set; }
```

**Saved settings.** Charts, workspaces and templates save every public property, and NinjaTrader restores them over `SetDefaults`. Three rules follow from that:
- **Brushes** are `[XmlIgnore]`, with a `[Browsable(false)]` string twin that serializes them.
- **To change a default for charts that already exist, rename the property.** A saved instance keeps its old value under the old name. V2 v2.17.1 renamed every line show/style property so saved charts picked up the new line families. The Strength indicator renamed its font-size property so a new default size applied.
- **To restructure settings, migrate once.** V2 v2.19.0 replaced per-line `Stroke` expanders with flat color/width/dash/opacity settings. `MigrateLegacyStyles` copies a saved chart's old strokes into the new settings the first time it loads, then clears them.

**Plots are restored too.** A plot added in `Configure` comes back from the workspace as well, so `Values` can be shorter than `Plots` at startup. V2 v2.3.2 indexes its marker plots from the end. `BreakevenArrows` adds all its plots (breakeven plus 10 targets) in `SetDefaults` and never adds any in `Configure`.

## 11. Native price markers from plots that never draw

**Decision.** `BreakevenArrows` and V2 put their levels on the price scale as NinjaTrader's own markers. The trick is to use plots as data carriers: one plot per level, a value on the current bar, and an `OnRender` that never calls `base.OnRender`, so the plots never draw as lines.

**Why.** The markers look and behave like the platform's own (Chart Trader's flags, the last-price marker), and they stay readable when the line is off screen. V2 v2.17.2 even darkens each marker's color slightly, so that NinjaTrader picks white text instead of black on bright colors.

**Cost.** Chart Trader paints its position and order flags after every indicator, so no z-order puts a marker in front of them. `BreakevenArrows` v1.3.0 detects when a flag or the last-price marker covers one of its markers, and only then draws a short dash in the marker's color inside the panel ([PROBLEMS](PROBLEMS-AND-SOLUTIONS.md#the-breakeven-marker-vanished-behind-chart-traders-flag)).

## 12. On-chart controls and keyboard input

Several indicators put WPF controls on the chart through `ChartControl` / `UserControlCollection`: V2's length box, the Strength indicator's four strength boxes, `EvansBarStopEntry`'s floating buttons, `RedNewsLines`' cards.

- **Keys belong to the chart.** NinjaTrader treats digits and letters typed anywhere on a chart as the start of an instrument change, even while a `TextBox` has focus. V1 and V2 mark every key handled in the box's `PreviewKeyDown`. The Strength indicator catches the raw window messages before WPF routes them:

```csharp
// EvansSwingVolumeStrength: while a strength box has the keyboard, take WM_KEYDOWN / WM_CHAR first
System.Windows.Interop.ComponentDispatcher.ThreadFilterMessage += OnThreadFilterMessage;
...
if ((mods & (System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Alt)) != 0)
    return;                      // Ctrl / Alt shortcuts still reach NinjaTrader
if (m == WM_CHAR) { handled = true; return; }   // the text comes from WM_KEYDOWN below
...
handled = HandleBoxKey(t, tb, vk, (mods & System.Windows.Input.ModifierKeys.Shift) != 0);
```

- **Remove exactly what you added.** `RedNewsLines` v2.2.1 removes a card from the collection it was captured into, and a new instance sweeps any tagged leftovers. Cleanup that went through the chart left frozen cards behind when the chart was already detached.
- **Never block the chart.** Cards are `IsHitTestVisible = false`, except the morning brief, which is clicked to dismiss.

## 13. Readable, non-redundant visuals

Two rules from the developer's reviews shaped every later indicator:

- **Every visual must say something the chart doesn't already show.** A background tint that repeated the candle color, and a whole swing-structure layer, were removed for that reason. The Stack's corner readout stayed optional (off by default), because the lines and labels at price are what the developer reads.
- **Text is white, bold, about 16 pt, on a solid black box, pixel-snapped.** Direction and strength go into line color and shade, never into the text's color or opacity.

The research behind V2's candle colors came to the same place. No EMA-based coloring that was tested predicted the next 16 bars better than chance (about 50%), so the colors that shipped describe where price sits against a hidden regression and make no forecast.

## 14. Compiling and knowing what is running

NinjaTrader is both the compiler and the runtime, and on this machine there was no command-line compiler.

- NinjaTrader compiles when a file in `bin\Custom` is saved (reliably only while the NinjaScript Editor is open). [tools/nt_compile.ps1](../tools/nt_compile.ps1) sends F5 to the editor, waits for `NinjaTrader.Custom.dll` to be rewritten, and reloads the chart tabs.
- A failed compile writes no log; the old assembly simply stays loaded. The DLL's timestamp is the only external signal, and the errors are visible only in the editor.
- A chart can keep running the previous build after a successful compile until its NinjaScript is reloaded. That is why the newer indicators put their version in their description or status text.

---

## File map

| Path | What |
|---|---|
| `Indicators/EvansIndicators/VolWLinReg*.cs`, `RegressionCalculator.cs` | The regression family (§3, §4) |
| `Indicators/EvansIndicators/EvansSwingVolume*.cs`, `EvanVolumeClassifier.cs`, `VolHeatmapBands*.cs` | Volume readers (§6) |
| `Indicators/EvansIndicators/EvansPriceActionColor.cs`, `EvansFloatingBody.cs`, `EvansTimeBand.cs` | Bars and price action |
| `Indicators/EvansIndicators/VwlrbLineRecorder.cs`, `SwingFadeBands.cs` | Research studies on the chart |
| `Indicators/EvansIndicators/EvansBarStopEntry.cs`, `BreakevenArrows.cs` | Trading aids (§9, §11) |
| `Indicators/EvansIndicators/SessionBreaks.cs`, `RedNewsLines.cs`, `QuickPriceAlert.cs`, `EsDailyBrief.cs` | Sessions, news and alerts (§8) |
| `tools/nt_compile.ps1` | Compile helper (§14) |
