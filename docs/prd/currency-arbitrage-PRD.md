# Currency Arbitrage PRD

Port the live Currency Exchange arbitrage watcher from `poe2-helper` into GameHelper as a plugin. Core market data comes from game memory, not OCR.

This document records the source behavior, the GameHelper mapping, and the locked product decisions.

## Problem Statement

PoE2 Currency Exchange has a two-sided order book. A player can buy a target currency with Exalted / Chaos / Divine, sell it back into another base, and convert bases against each other. Spreads exist, but the in-game UI does not compute:

- whether a round trip is profitable after inventory depth
- how large a fill still stays profitable
- how much Divine is earned per million Gold of exchange fees
- which current-target quotes to pin while scanning other pairs

`poe2-helper` already does this by screenshot OCR. That path is language-fragile, Alt-gated, and outside this project. GameHelper already knows when the Currency Exchange panel is open and already reads the item list from memory. The player wants the same arbitrage product here, driven by memory reads, with GameHelper overlay and localization.

## Solution

A GameHelper plugin named **CurrencyArbitrage**.

While the Currency Exchange panel is open, the plugin:

1. Reads the selected Want / Have pair and both order books from UI memory.
2. Caches those books. If the pair is E/C/D vs E/C/D, that writes a live reference rate.
3. Fills any missing E:C / E:D / C:D rate from MarketPrices and marks it estimated.
4. Computes round-trip routes for the current target.
5. Draws the trader HUD: reference rates, mode, ratio toggle, current routes, and **favorites**.

Favorites are required. The source leaderboard is out of scope. There is no manual rate typing.

The player still clicks the trades. The plugin does not place, confirm, or auto-click exchange orders.

Identity is `InternalName` (and metadata path). Localized names are display-only, resolved through ItemCatalog aliases for English / zh-CN / zh-Hant. Base currencies are Exalted, Chaos, and Divine only.

## User Stories

1. As a trader, I want an overlay only while Currency Exchange is open, so it does not clutter the rest of the game.
2. As a trader, I want the overlay to hide as soon as I close the exchange, so leftover HUD does not sit on the world.
3. As a trader, I want a brief hold through a one-frame visibility flicker, so the overlay does not blink when the panel rebuilds.
4. As a trader, I want Want and Have identified from memory even if my client is English, Simplified Chinese, or Traditional Chinese, so language does not break the cache.
5. As a trader, I want target items keyed by internal name, so OCR-style fuzzy name matching is not required.
6. As a trader, I want the GameHelper overlay to show the current target's localized name as a header, so I can confirm the pair when the ImGui window is not sitting on the in-game Want/Have labels.
7. As a trader, I want Available (ask) and Competitive (bid) rows with ratio and stock, so the engine sees the same book I see.
8. As a trader, I want up to five order-book rows for item-vs-base pairs, so depth beyond the top quote is used for fill size.
9. As a trader, I want only the top row recorded for base-vs-base pairs, because that row is the reference rate.
10. As a trader, I want a snapshot ignored until it is stable for two consecutive reads, so a mid-refresh book does not poison the cache.
11. As a trader, I want a snapshot with an incomplete top row ignored, so a half-drawn book is not treated as a real quote.
12. As a trader, I want browsing Whetstone/Exalted then Whetstone/Divine to assemble a complete route, so I do not have to keep both books on screen at once.
13. As a trader, I want flipping Want and Have to store the same target book, so I can scan from either side of the pair.
14. As a trader, I want Exalted/Chaos, Exalted/Divine, and Chaos/Divine rates recorded from live books, so cross-base routes can close.
15. As a trader, I want those three pairs shown as `E:C`, `E:D`, and `C:D` with age, so I know which conversions are live.
16. As a trader, I want a live E/C/D book to beat MarketPrices for that pair, so a quote I just opened is what the route uses.
17. As a trader, I want a missing or expired live rate to fall back to MarketPrices and show `~`, so I can still close a cross-base route without opening E:C.
18. As a trader, I do not want a text box to type E:C / E:D / C:D, so the HUD cannot be poisoned by a stale typed number.
19. As a trader, I want live books and live rates to expire after thirty minutes, so an old exchange quote cannot outrank a fresh MarketPrices estimate.
20. As a trader, I want positive routes listed first, then by ROI, so the overlay answers "what pays" immediately.
21. As a trader, I want a negative route still shown when it is the current pair, so I can see that this spread does not pay.
22. As a trader, I want Normal mode to take the ask then the bid, so it models lifting the book now.
23. As a trader, I want Slow mode to post at the bid then sell into the ask, so it models maker-style waiting.
24. As a trader, I want Slow mode to allow same-base routes (buy and sell in Chaos), so I can harvest a single book's spread.
25. As a trader, I want Normal mode to ignore same-base routes, so it does not pretend an immediate lift-and-hit on one book is a fill.
26. As a trader, I want fill size chosen as the largest unit count that still profits, so I know how far into the book I can go.
27. As a trader, I want buy cost rounded up and sell proceeds rounded down, so integer orbs are not assumed fractional.
28. As a trader, I want Slow-mode inventory converted between target units and base stock using the row ratio, so 400 Chaos at 80 each is 5 targets, not 400 targets.
29. As a trader, I want a Ratio view that uses only the first order level, so a thin top-of-book spread is visible even when whole-book ROI rounds to zero.
30. As a trader, I want Ratio view to keep the displayed left/right quantities, so `16.5 E buy 1` matches the row I see.
31. As a trader, I want ROI as a percent with one decimal, so I can compare routes at a glance.
32. As a trader, I want Divine per million Gold (`d/m`) on each route, so fee-heavy pairs can be ranked by gold efficiency.
33. As a trader, I want `d/m` to include the target fee, the sell-base fee, and the closing-base fee, so Gold cost is the full round trip.
34. As a trader, I want same-base Slow routes to skip a closing-base fee, because no third exchange exists.
35. As a trader, I want missing target fees treated as zero and marked estimated (`~d/m`), so unknown items still show a number.
36. As a trader, I want `d/m` to use a live Divine conversion when one is fresh, otherwise MarketPrices, marked `~` when estimated.
37. As a trader, I want `d/m` unknown (`?d/m`) only when neither a live Divine rate nor MarketPrices has one.
38. As a trader, I want non-positive routes to omit `d/m` while still showing ROI, so a loss is not dressed up as gold efficiency.
39. As a trader, I want a 收藏 button on each of the current top-three routes, so I can pin a snapshot I intend to execute.
40. As a trader, I want at most three favorites per target, so the pin list stays short.
41. As a trader, I want starring the same snapshot again to remove it.
42. As a trader, I want a 删除 control on each favorite, so I can drop a pin without recreating it.
43. As a trader, I want favorites stored as the exact displayed snapshot, not live-recomputed, so a pin does not silently change when the book moves.
44. As a trader, I want favorites for the current target only, gold and above the live routes, so pins are not mixed with other items.
45. As a trader, I want a favorite to keep the format it was saved in (ratio line or fill-size line), even if I later toggle 比例.
46. As a trader, I want a toast when a favorite is added, removed, or rejected because the slot is full.
47. As a trader, I want pause/resume analysis, so I can freeze the cache while I think or click.
48. As a trader, I want pause to stop recording new books, not to hide the overlay or clear the cache.
49. As a trader, I want cache, favorites, mode, ratio view, and pause restored after GameHelper restart.
50. As a trader, I want settings in the plugin panel: enable overlay, show debug, pause default, and overlay opacity/scale if needed.
51. As a trader, I want UI strings in English, Simplified Chinese, and Traditional Chinese.
52. As a trader, I want base labels shown as `E` / `C` / `D` in the overlay, matching the source HUD.
53. As a trader, I want large amounts shown as `1.2k` when they exceed 999, so rows stay one line.
54. As a trader, I want green for live known rates / profit, amber for MarketPrices estimates, red for truly missing rates / loss, and gold for favorites, so I can see what is live.
55. As a trader, I want viewing a base-vs-base pair to keep showing reference rates even when current-target routes are empty.
56. As a developer, I want a separate debug window with hover Freeze, so I can dump Want/Have, row text, child paths, and item pointers without scanning the whole UI tree every frame.
57. As a developer, I want exchange child paths frozen inside the plugin after they are confirmed, so users never type offsets.
58. As a developer, I want the route engine testable with fixed snapshots and no running game.
59. As a developer, I want a failing SelfCheck if Normal/Slow, ratio ROI, fill sizing, invert-sides, TTL, favorites, MarketPrices fallback, or `d/m` drift from the spec.
60. As a player who is not trading, I want this plugin disableable, so it does no work when off.
61. As a player, I want this plugin not to fight LootValue's owned-stack labels on the item list.
62. As a player, I want no auto-clean, ritual clicker, island rumours, or potion features from `poe2-helper`.
63. As a player, I want no screenshot capture, OCR models, or Alt-held scan requirement.
64. As a player, I want MarketPrices used only for E/C/D conversion fallback, never as an item order book.
65. As a player, I want GameHelper foreground and overlay rules respected, so the HUD hides with the rest of the helper when the game is not focused.

## Presentation

This is the source trader HUD. GameHelper must show the same information, in the same grouping, with the same string shapes. ImGui instead of Win32 layered windows is the only visual adaptation.

### Player loop

1. Open Currency Exchange. Trade HUD appears. `E:C` / `E:D` / `C:D` show MarketPrices estimates with `~` until a live book replaces them.
2. Pick a target vs Exalted. Ask/bid cache. A cross-base route can already close using the MarketPrices conversion.
3. Pick the same target vs Chaos or Divine. Live books refine the route. Opening E vs C writes a live rate that beats the estimate.
4. Pin up to three snapshots for the current target. Switch pairs; pins for this target stay until deleted. Execute the trades by hand in the game UI.

Pause freezes recording. It does not hide the HUD or wipe pins.

### Trade HUD

Source: large overlay over the exchange. GameHelper: one movable ImGui window.

- Header: localized current target name. Source omitted this because it sat on the Want/Have labels; GameHelper must add it.
- Favorites, current target only, max 3, gold, above live routes, each with 删除.
- Three reference cells, always in order `E:C`, `E:D`, `C:D`. Display only. Live book beats MarketPrices. No typing.
- Mode button: `正常` (green) / `慢速` (amber). Toggles immediately and recomputes routes.
- `比例` button: gray off, green on. Switches only the live-route list, not saved favorites.
- Live routes, max 3. 收藏 on the left of each row. Green if ROI/profit > 0, otherwise red.
- Pause control on this window (source kept pause on a separate help HUD we are not porting).

Hides when the exchange closes, after a short flicker hold. F10-style hide-all follows GameHelper overlay visibility.

### String shapes (must match)

Base letters are always `E` / `C` / `D`.

Amounts over 999: one decimal plus `k` (`15300` → `15.3k`). Otherwise the integer.

Age: `now`, `5m`, `2h`, `1d`.

**Reference, live:** `E:C  0.0526:1  5m`  
**Reference, MarketPrices:** `E:C  ~0.0526:1`  
**Reference, missing both:** `E:C  未獲取`  
Ratio is left-per-one-right, trailing zeros stripped. `~` means estimated.

**Ratio live row / ratio favorite:**  
`E->D 16.5E买1 20卖1D 65.5% 427.4d/m`  
Shape: `{Buy}->{Sell} {BuyPrice}{Buy}买{BuyQuantity} {SellQuantity}卖{SellPrice}{Sell} {ROI:.1f}%{dm}`  
Keep the order-book left/right quantities. Do not invert them into a unit price.

**Fill-size live row / fill-size favorite:**  
`E->C  57E->57件->68C->68E  +19.3% 427.4d/m`  
Shape: `{Buy}->{Sell}  {Investment}{Buy}->{Units}件->{SaleProceeds}{Sell}->{Return}{Buy}  {ROI:+.1f}%{dm}`  
This is the executable size, not the first quote.

**d/m suffix:**

- unknown: ` ?d/m`
- known but profit ≤ 0: omit
- known: ` 427.4d/m` (one decimal)
- estimated (missing target fee or MarketPrices Divine rate): ` ~20.2d/m`

### Favorite rules (required)

- 收藏 snapshots whatever is currently displayed on that live row: a ratio line in 比例, a fill-size line otherwise.
- Same snapshot again unpins it.
- Fourth pin on that target is rejected with toast `收藏已满，请先删除一条`.
- Add toast `已收藏比例`; unpin toast `已取消收藏` (source wording, keep it).
- 删除 removes by index from the current target only. Other targets' pins stay.
- Pins are not live. A later book change, mode change, or 比例 toggle must not rewrite them.
- Persist across GameHelper restarts.

### Colors

- Green `(35, 220, 75)`: live rate, 正常, 比例 on, profit route, pause-off.
- Red `(230, 40, 35)`: missing live and MarketPrices, loss route, 删除, pause-on.
- Amber `(230, 180, 35)`: 慢速, MarketPrices estimate.
- Gold `(255, 220, 80)`: favorite lines.
- Gray `(145, 145, 145)`: 比例 off, 收藏 button.
- Panel fill `(22, 18, 14)`, frame `(106, 78, 38)`.

### Not shown

Leaderboard panel. Manual rate editor. OCR status, capture hotkeys, ritual/island/clean/potion help buttons. Those are source-only.

## Implementation Decisions

### Modules

Four modules. No fifth "framework".

1. **ExchangeReader**
   - Input: visible Currency Exchange panel.
   - Output: a snapshot `{ WantId, HaveId, Available[], Competitive[] }` or "not a complete book".
   - Finds Want / Have by item pointer / metadata path when present; otherwise UI text resolved through ItemCatalog aliases.
   - Reads ratio and stock per visible order-book row.
   - Uses a fixed child path after it is proven in the debug window. No per-frame full-tree scan.
   - Does not own overlay, cache, or fees.

2. **ArbitrageEngine**
   - Deep module. No GameHelper types.
   - Ports `poe2-helper` cache behavior: record snapshot, invert sides, reference rates, Normal/Slow routes, first-level ratio routes, favorites, TTL, persist. No leaderboard.
   - Target id is `InternalName`. Bases are `E` / `C` / `D` mapped from known internal names (Exalted, Chaos, Divine).
   - Exact rational arithmetic for ratios, costs, and `d/m`. Integer orb amounts use ceil on buy and floor on sell.
   - Public surface: `Record`, `Routes`, `RatioRoutesFor`, `ReferenceRates`, `Favorites`, `SetMode`, `ToggleRatioView`, `SetAnalysisEnabled`, load/save.

3. **ExchangeFees**
   - Lookup Gold fee by `InternalName`.
   - Seeded table, not a live scrape on every launch.
   - Missing fee is allowed: `d/m` becomes estimated, route ROI still computes.

4. **Overlay + plugin shell**
   - `PCore` plugin. Settings, localization, enable/disable.
   - Overlay window while the exchange is open: reference rates, mode, ratio toggle, current routes (max 3), favorites (max 3), pause.
   - Independent debug window, ItemCrafter-style, with Freeze.
   - Reads MarketPrices only for E/C/D fallback. Does not change LootValue, MarketPrices schema, or ItemCatalog schema.

### Source algorithm that must not drift

These are product rules, not implementation trivia:

- `book.buy` = Available/ask when Want is the target. `book.sell` = Competitive/bid.
- Want=base and Have=target inverts both books.
- Both-base snapshots write reference rates, not item books.
- Normal buy levels = ask, sell levels = bid. Slow is the reverse.
- Cross-base routes need `sell -> buy` (or inverse): a live rate younger than 30 minutes, else MarketPrices, marked estimated.
- Fill search is binary search for the largest profitable unit count; if none, evaluate at max size for a negative display route.
- Ratio view ROI is first-level only: `saleProceeds * conversion / buyCost - 1`.
- `d/m` Gold = target fee + sellAmount * sellFee [+ closedReturn * buyFee when bases differ]. Then `(profit / gold) * (buy->Divine) * 1_000_000`.
- Favorites are display snapshots, 3 per target.
- Persist mode, ratio view, analysis enabled, rates, books, favorites. Do not persist a leaderboard.

### Data and identity

- Do not match on displayed names.
- Resolve any leftover UI string through ItemCatalog English / zh-CN / zh-Hant aliases to `InternalName`.
- If identity cannot be resolved, drop the snapshot and show it in the debug window. Do not invent a name from an id.
- Item order books never come from MarketPrices. Only E:C / E:D / C:D may fall back to it, and only when no live rate is younger than 30 minutes.
- Currency Exchange gold fees stay plugin-local. They are not a new ItemCatalog field unless a later shared consumer appears.

### UI

- Overlay is an ImGui window, user-movable, shown when `CurrencyExchangePanel` is visible and the plugin is enabled.
- Overlay is not a Win32 click-through HUD and is not anchored by screenshot templates.
- Reference-rate cells are display-only. Mode and Ratio are buttons. Favorites use star / delete.
- Pause lives on the overlay and in settings.
- Debug window is separate and off by default.

### Persistence

- Plugin settings: overlay on, debug on, last window positions, pause default.
- Engine cache: JSON next to the plugin config, atomic replace, same fields as the source cache translated to internal ids.

### Interaction with existing GameHelper features

- Reuse `CurrencyExchangePanel` visibility and `PluginUiElementReflection` for rects/children/text.
- Reuse ItemCatalog for display names and alias resolution.
- Do not add live order books to core MarketPrices.
- Do not draw on top of LootValue's item-list owned-stack labels; this overlay is the trade HUD, not the browser list.

### Implementation order

1. ArbitrageEngine + SelfCheck, using fixtures from the source tests. No game required.
2. ExchangeFees table keyed by internal name.
3. Debug window + ExchangeReader path finding on a live exchange panel.
4. Overlay wired to real snapshots.
5. In-game verification of Normal, Slow, invert-sides, base rates, `d/m`, persist, and localization.

Do not claim the feature works after step 4. Step 5 is required.

## Testing Decisions

Good tests assert external behavior: given snapshots, the routes / ROI / fills / `d/m` / persist output. They do not assert child-path integers or ImGui layout.

Test the engine. That is the product.

- **ArbitrageEngine.SelfCheck**: port the source cache tests as fixed, in-process assertions. Must cover at least: direct round-trip profit and fill size, invert Want/Have, missing-leg yields no route, live reference-rate direction and 30-minute TTL then MarketPrices fallback, negative route display, Slow same-base spread, first-level ratio ROI vs whole-book ROI, cross-base first-level conversion, `d/m` fees / estimated / unknown / non-positive omission, favorite cap and exact-snapshot toggle, persist round-trip. Skip source leaderboard tests and source manual-rate tests.
- **ExchangeFees.SelfCheck**: known internal names return the seeded fee; unknown names are missing, not zero-disguised-as-known.
- **ExchangeReader**: no unit test against live memory. Prove it with the debug window and an in-game pass: Want/Have ids, five ask rows, five bid rows, base-vs-base top row, invert-sides, incomplete top row rejected.
- Overlay and settings: visual check against the source HUD and this repo's localization habit. No screenshot tests.

Do not add a test framework. Follow the existing plugin SelfCheck pattern.

## Out of Scope

- Auto-clicking, auto-filling, or confirming Currency Exchange trades.
- OCR, screenshot sampling, anchor templates, Alt-held scan.
- Ritual helper, Island Rumours, auto-clean, auto-potion, and the source top-left help HUD that hosts those buttons.
- Using MarketPrices as an item order book. It is allowed only as E/C/D conversion fallback.
- Bases other than Exalted, Chaos, Divine.
- Greater / Perfect exalted or chaos as extra bases.
- Gold as a quote currency.
- Multi-hop routes that need a third item (A→B→C→A beyond one target plus bases).
- Fee scrape UI in v1. Seed the table; refresh tooling can wait.
- Changing LootValue's Currency Exchange owned-stack overlay.
- Promoting order books into core GameHelper data sources.
- The source leaderboard (best-ROI / positive-count scan memory). Pins cover the same job for the current target.
- Manual typing of E:C / E:D / C:D rates.

## Further Notes

### Source facts

- Overlay is shown when the exchange page is detected, not when Alt is held. Alt only gated OCR. Memory reads do not need Alt.
- Cache TTL is 30 minutes for live books and live E/C/D rates. After that, MarketPrices fills the conversion and is marked estimated.
- Favorites survive restart. Overlay does not stay up while the panel is closed.
- Source TODO items "慢买模式" and "每百万能赚的 D 数" are already implemented there and are in scope here.

### Locked decisions

- Watch-only. No trade clicks. Reader does not collect button coordinates.
- Continuous memory read while the panel is open. No Alt gate.
- Overlay only while the panel is open.
- No manual E:C / E:D / C:D typing. Primary source is the pair the user actually opens in Currency Exchange (e.g. E:D). MarketPrices is only a fallback when that live rate is missing or older than 30 minutes, marked `~`. Data Sources is not required for the HUD to work.
- MarketPrices is never an item book.
- Bases: Exalted, Chaos, Divine only.
- Fee table: seeded by InternalName. No refresh UI in v1.
- Plugin name: CurrencyArbitrage.
- Engine tests via SelfCheck. Reader proven in-game. No leaderboard tests.

### Known implementation risk

The live order-book UI tree is not in this repo today. LootValue only reads the item list under the known Currency Exchange root. Reader paths must be found with the debug window on a real panel, then frozen. If Want/Have are text-only with no item pointer, catalog alias resolution is the fallback, never a fabricated name.
