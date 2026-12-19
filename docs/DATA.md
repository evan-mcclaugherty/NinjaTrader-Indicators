# Data sources and files on disk

What each indicator reads, and every file it writes. None of these files, and no market data, are in this repository.

## Data the indicators read

| Source | Used by | Notes |
|---|---|---|
| NinjaTrader's bars and ticks for the chart's instrument | every indicator | Market data belongs to the exchange and the data provider and is not redistributed here. |
| Extra data series added in code (`AddDataSeries`) | `EvansSwingVolume`, `EvansSwingVolumeStack`, `EvansSwingVolumeStrength` (1 tick, for delta), `EvansSwingVolumeStack` (two minute series, 15 and 45 by default), `EvansTimeBand` (N seconds), `VolWLinRegBandsDetrended` (optional finer display bars) | See [ARCHITECTURE.md](ARCHITECTURE.md) §6. |
| NinjaTrader Order Flow+ cumulative delta (`OrderFlowCumulativeDelta`, bid/ask, per session) | the three swing-volume indicators | Needed only for the delta divergence arrows and the buying/selling percentages. |
| The account's executions and position | `BreakevenArrows` | Read through NinjaTrader's API; nothing leaves the machine. |
| Forex Factory's public weekly calendar feed (`https://nfs.faireconomy.media/ff_calendar_thisweek.json`) | `RedNewsLines` | One chart fetches; every chart reads the shared result. Backs off after repeated failures. |
| A JSON brief in a private GitHub repository, through the GitHub contents API | `EsDailyBrief` | The read-only token is read from a file at fetch time and never stored in code or settings. The owner and repository are settings (the default owner is a placeholder). Keys read: `headline`, `big_picture`, `yesterday`, `today`, `drivers`, `risks`, `levels`, `annotations`, `events`, `terms`, `lesson_fundamentals`, `lesson_price_action`, and their fields. |
| Sound files in NinjaTrader's own `sounds` folder, or a chosen `.wav` | `QuickPriceAlert`, `RedNewsLines`, `VolWLinRegBandsV2` | Alert sounds. |

## Files the indicators write or read on disk

All paths are under `Documents\NinjaTrader 8\`.

| File | Written by | Contents | Why |
|---|---|---|---|
| `BreakevenArrows\trades.txt` | `BreakevenArrows` | One line per account and instrument: `account\|instrument\|side\|qty\|entryQty\|exitQty\|entryValue\|exitValue\|lastFillTicks` | After a restart NinjaTrader can lose the earlier fills of an open trade; the saved trade lets the breakeven continue. It is used only when it matches the live position. |
| `RedNewsLines\calendar_cache.txt` | `RedNewsLines` | The week's start date, then the last good feed JSON | The week's events still show after a restart during a feed outage. |
| `RedNewsLines\known_titles.txt` | `RedNewsLines` | Red-news titles already seen | So a title it has never seen before can raise a one-time question card. |
| `RedNewsLines\restricted_added.txt` | `RedNewsLines` | Titles the trader marked as restricted from that card | Kept in addition to the setting. |
| `es-daily-brief\token.txt` | the trader (read by `EsDailyBrief`) | A read-only GitHub token | Keeps the secret out of code and out of saved workspaces. |
| `es-daily-brief\es-daily.cache.json` | `EsDailyBrief` | The last good brief | The chart still shows the last brief when GitHub or the connection is down. |
| `LineStudy\<instrument>_<period>_<hours>_bars.csv` and `_meta.txt` | `VolWLinRegBandsV2` (Record Lines, off by default) and `VwlrbLineRecorder` | Every closed bar with its regression and σ as of that bar (`time,open,high,low,close,volume,reg,sd,session_start`), and the settings that move a line | Input for the Python study in the separate **PriceActionBarReader** repository. |
| `LineStudy\<...>_<tag>_events.csv` | the Python study (read by `VwlrbLineRecorder`) | Channels, lines and tags to draw | The study's results drawn back on the chart it came from. |

The repository's [.gitignore](../.gitignore) excludes these folders and file types.
