# AI Stardew Valley (`AI星露谷`)

> Bring Pelican Town's villagers to life.

[中文说明](README.md) · **English**

- **Version**: `1.1.0` ([Release Notes (ZH)](docs/更新说明.md))
- **Requirements**: Stardew Valley 1.6+ / SMAPI 4.0+
- **Author**: 远古牛哥 (Yuangu Niuge)
- **Nexus Mods**: [Mod #41031](https://www.nexusmods.com/stardewvalley/mods/41031)
- **Source Repository**: <https://github.com/sesebaby/AI-Stardew-Valley>

AI Stardew Valley is an AI-driven social, town-life, and economy expansion mod for *Stardew Valley*. Villagers converse using your own AI API, remember past events, spread rumors, chat on the street and in the in-game town group, meet up on schedule, help out on the farm, write letters, send named gifts, and participate in an autonomous town economy with fluctuating markets, commissions, newspapers, auctions, elections, court hearings, and seasonal fashion.

---

## Notice for Nexus Mods Staff & Reviewers

This repository is the clean, source-available codebase built exclusively for **Nexus Mods (#41031)**:

1. **100% Bring-Your-Own-Key (BYOK) & Local LLM Only**:
   - All previously bundled/hosted server features, user accounts, free-tier token quotas, telemetry/machine-ID reporting, and promotional click-tasks have been **completely removed** from this codebase and are not compiled or shipped.
   - Default configuration starts with `AiConnectionMode = "own"` and empty gateway/model fields (`CustomLlmBaseUrl = ""`, `CustomLlmModel = ""`).
   - Players connect any OpenAI-compatible API endpoint (cloud providers or local servers via one-click presets for **Ollama**, **LM Studio**, **llama.cpp**, and **KoboldCpp**).
   - No external server connections are made automatically unless the player explicitly configures their own endpoint (plus an optional read-only fetch of the community AI opt-out list at `stardewmodding.wiki.gg/wiki/AI_Mod_Exclusion.json`).
2. **Strictly Non-Commercial & No Paywalls**:
   - Completely free with zero paywalls, zero donations/ads/promo links in-game, and zero source-code or feature gating.
   - Governed by the non-commercial license in [LICENSE](LICENSE) (`AINC-1.0`).
3. **Zero Bundled Third-Party Mods or Presets**:
   - The release archive contains **only** this mod (`AIStardewValley`). No third-party mods (such as *The Stardew Squad* or *Stardew Thief*) are bundled.
   - Companion following, farm chores, and mine combat were written from scratch using our own interfaces (inspired conceptually by *The Stardew Squad* and *AliveNpcs*, with zero copied code).
   - Built-in character cards and personality anchors cover **only the 35 vanilla villagers**. Villagers from third-party expansion mods (such as SVE, East Scarp, or Ridgeside Village) are read dynamically from game data or customized by the user, and the mod respects community AI opt-out lists (`OptOutListOn`).
4. **Automated Build-Time Compliance Verification**:
   - Running `python3 -I tools/pack.py` builds in Release mode and automatically scans every output `.dll`, all 12 `i18n/*.json` locale files, and `assets/` to fail the build if any server/account/telemetry symbol, external URL, nested archive, or third-party `manifest.json` is present.
5. **Optional Adult Mod Compatibility (Off by Default)**:
   - Recognizes event IDs for *Xtardew*, *Valley Girls*, *LAtardew*, and *Polyamory Sweet* only as metadata identifiers (`assets/adult/adult_events.json` contains zero adult dialogue or event text).
   - Disabled by default; activates only if the player installs those mods and explicitly turns the toggle on.

---

## Feature Highlights

> Detailed illustrated documentation (43 sections) is available in [docs/新功能指南.md](docs/新功能指南.md) (Chinese) and screenshots in `docs/images/new-features/`.

### AI Dialogue, Memory & Custom Characters
- **Contextual AI Dialogue & Quick Replies**: Multi-turn villager conversations driven by character persona, friendship hearts, weather, and recent town history (with a "keep private" option to skip gossip). Returns 3 tonal quick-reply options in the same request alongside 6 procedural portrait micro-animations and `<think>` block stripping.
- **Local LLM Presets & Gateway Resilience**: One-click endpoint presets for **Ollama / LM Studio / llama.cpp / KoboldCpp**, multi-key rotation (comma/semicolon-separated), primary/backup model fallback, 3-tier routing (`Fast` / `Standard` / `Story`), `TokenSaverMode`, and an in-game hand-drawn **Token Ledger**.
- **14-Day Event Ledger & Personality Anchors**: Ebbinghaus forgetting-curve memory projection with evidence-anchored capsules, 5 highlight pin slots, 7-axis innate personality baselines across the 35 vanilla villagers, and soft drift limits.
- **Child Dialogue & Growing Up**: Walkable toddlers gain age-appropriate chat; children grow through school age (attending Penny's classes with a mini backpack) to teens with 4 nurture-driven specialties and evolving bedroom props.
- **In-Game Character Creator Workbench (`v0.8.1` / `v1.0.2`)**: Built-in vanilla `FarmerRenderer` sprite/portrait generator, 4-tab editor, `AISV1:` share codes, zero-restart hot reload, exportable `640×380` Villager ID PNGs, and autonomous adventurer encounters in mines/Skull Cavern/Volcano.

### Town Life, Social & Events
- **Gossip, Street Banter & Conflicts**: 36 real-time player awareness triggers, gossip spread with distortion tracking and newspaper clarifications, Friday saloon eavesdropping, ambient NPC-to-NPC street chats, `T` chat-box proximity talk, plus marital cold wars and street brawls with 4-way intervention (`ConflictInterventionMenu`).
- **Phone & Farm Computer Shell (`F9` / `J` / `F8`)**: Compact 8-tile home screen + collapsible folders, 3 material skins (Cabin / Forest / Starry), animated wallpapers, tiered notifications, pure immersion mode (`F8`), and a 6-light `SelfCheckPanel` (`aisv_selfcheck`).
- **In-Game Apps**: Messenger (with 9 proactive NPC text types & real-scene selfies), Residents Group Chat, Today overview, PelicanGram, Mood Forecast, Gossip Tree, Village Relation Web, Year Review, Classifieds, Who Said It, Agenda, Horoscope, Observatory, Junimo Pet, Perfection, Todo, Pomodoro, Birthdays, Aquarium, Cookbook, Museum, and Author Anecdotes (offline `assets/author/anecdotes.json`, zero external URLs).
- **Written Letters, Diaries & Outings**: Milestone/miss-you/birthday letters, daily journal with one-click hardcover PDF export, 63 light outing scripts, 5 formal three-act date venues with AI reverse proposals and Polaroid wall album (`v0.8.0`).
- **Self-Contained Companions & Tactical Wheel**: Villagers accompany you, perform farm chores (water, harvest, forage, clear debris, tend animals), fish beside you, and join mine/Volcano runs with a `G` / `LB` 4-quadrant tactical wheel.

### Town Economy, Politics, Court & Fashion
- **Market, Commissions & Villager Wallets**: Fluctuating crop/artisan prices with festival spikes and anti-dumping curves, chained commissions, errand requests, NPC wallets/ledgers, and loans/bar tabs.
- **Farmer's Supermarket (`v0.7.6` / `v0.7.7`)**: Constructible farm shop via Robin with 6 shelf types, SDV 1.6 Context Tag classification, freshness tracking, 1★–5★ decor progression, blind boxes, Pierre competition/negotiation endings, cashier minigame, and natural-language high-value bargaining (`BargainMenu`).
- **Pelican Town Auction (`v1.0.0`)**: Saturday evening antique salon stage (and optional Wed/Fri underground midnight auctions) with deterministic `MaxWTP` bidding, multiplayer CAS escrow, and stolen-goods detection.
- **Mayor Election & Municipal Council (`v1.0.1`)**: Summer 14 / Winter 14 town-square debates, 40/40/20 deterministic vote counting with chalkboard tallying, 3-pick-1 town buffs, and optional 6 municipal policy bills.
- **AI Court Hearings & Seasonal Mysteries (`v1.0.2`)**: 3-round community hearings for disputes/fines, optional seasonal mystery investigation with 4-layer anti-spoiler `CourtGuard`, parchment cross-examination, and sepia front-page *Pelican Town Weekly* prints.
- **Town Fashion & Photography (`v1.1.0`)**: Whole-town outfit awareness, Desert Festival Emily makeover sets, lossless 4-slot Ginger Island resort wear & `_Beach` sync, autonomous villager hat-wearing & wardrobe borrowing, Cursed Mannequin / urchin / horse / pet / Alien Rarecrow `(BC)126` hat reactions, autonomous villager photography, biweekly Friday Saloon Masquerade, and the "Guess the Outfit" app.
- **Co-op Parity (`v0.9.2`–`v1.1.0`)**: Host-authoritative state sync, farmhand BYOK `StateProposal` arbitration, CAS supermarket/auction/court/election locks, and multi-farmer rivalries.
- **12 Languages**: `zh`, `en` (`default`), `de`, `es`, `fr`, `hu`, `it`, `ja`, `ko`, `pt`, `ru`, `tr` (non-Chinese locales are machine-translated; PRs/corrections welcome).

---

## Repository Layout

```text
src/AISV.Core/          Pure domain logic, config, prompts, save models (no game DLL refs)
src/AISV.Game/          Stardew Valley 1.6 & SMAPI world integration
src/AISV.UI/            Hearth UI theme, Phone/Computer shell, menus, and dialogue UI
src/AISV.Integrations/  Optional soft-compatibility bridges (GMCM, Thief, Squad, etc.)
src/AISV.Mod/           SMAPI entry point, manifest.json, i18n/, and assets/
tests/AISV.Core.Tests/  xUnit test suite (1,898 tests)
docs/更新说明.md        Version release notes (Chinese)
docs/新功能指南.md      Full illustrated feature guide (Chinese)
docs/images/            In-game feature screenshots (157 PNGs)
tools/pack.py           Nexus release packager & compliance validator
tools/i18n-sync.py      12-language i18n extraction & sync script
tools/art/              Pixel/sprite preparation utilities (dev only)
tools/linux-game/       Local automated game test harness & fake AI server (not packaged)
```

---

## Installation & Setup

1. Install [SMAPI 4.0+](https://smapi.io/).
2. Extract the release archive (`AIStardewValley`) into your game's `Mods` folder.
3. Launch the game and load a save. Until an AI endpoint is configured, villagers fall back to vanilla dialogue.
4. Open **Settings > Common > AI Connection** (`F9` or phone item), enter your OpenAI-compatible API URL, API key (optional for local LLMs), and model name, then click **Test Connection**.
   - For local models, click **Ollama**, **LM Studio**, **llama.cpp**, or **KoboldCpp** at the top to auto-fill the local URL.
5. For diagnostics, check **Settings > Common > AI Status** (or run `aisv_selfcheck` in the SMAPI console; a redacted report is written to `Mods/AIStardewValley/debug/selfcheck.txt`).
6. **Before uninstalling** a save that has built a Farmer's Supermarket, run `aisv_store uninstall` in the SMAPI console inside that save, save the game, and then remove the mod.

---

## Hotkeys

| Key | Action |
|---|---|
| `F9` | Open Farm Computer / Shell menu |
| `J` | Open vertical Phone shell |
| `F8` | Toggle Pure Immersion Mode (hide non-essential HUD overlays) |
| `F6` | Open Gossip directly |
| `F7` | Open Farmer Profile ("About Me") |
| `T` | Speak in vanilla chat box to villagers within 5 tiles / join street chat |
| `KeyGroupTalk` (unbound by default) | Open dedicated map group-chat input bar |
| Hold `G` (Controller `LB` in mines) | Open 4-quadrant companion tactical wheel |
| Hold `Alt` + click NPC (Controller `LB`) | Bypass AI and trigger vanilla interaction |
| `Tab` / hover (Controller `RT`) | Supermarket shelf HUD card (`ShelfMenu`: `R/Y` restock, `L/X/LT` lock, `←→` price) |
| `Esc` (Controller `B`) | Cancel pending AI reply or go back / close menu |

All bindings can be customized via Generic Mod Config Menu or `config.json`.

---

## Building from Source

Requires **.NET 8 SDK** (for running tests on `net8.0`), **.NET 6 targeting pack**, and a Stardew Valley 1.6+ installation with SMAPI installed.

Build the mod:

```bash
dotnet build AISV.sln -c Release -p:GamePath="/path/to/Stardew Valley"
```

The compiled mod is output to `bin/AIStardewValley`.

Build a verified Nexus release zip (automatically validates assemblies, `i18n/*.json`, and `assets/`):

```bash
python3 -I tools/pack.py
```

Run the unit test suite (no game installation required):

```bash
dotnet test tests/AISV.Core.Tests
```

---

## Compatibility & Soft Integrations

- **Stardew Valley Expanded (SVE), East Scarp, Ridgeside Village, Sunberry Village, Visit Mount Vapius, Baldur's Village, and custom `Data/Characters` mods**: Dynamically read from game data with `EcosystemCompat` and community AI opt-out support (`OptOutListOn`).
- **The Stardew Squad**: Not required and not bundled. If installed alongside, villagers recruited by Squad are skipped by our companion system.
- **Stardew Thief**: Read-only observation only; thefts witnessed by villagers can affect gossip, store sales, and auctions.
- **Farmer's Store**: Runs alongside cleanly without stealing customers/staff (warns if default `F6`/`F7` keys overlap).
- **Law and Order SV**: Optional visual/hearing integration when installed.
- **Generic Mod Config Menu**: Full settings integration.
- **Open Mod API (`IAiStardewValleyApi`)**: Other mods can interact via `ModRegistry.GetApi("AIStardewValley.Core")` (toggleable via `OpenApiExtensionsOn`).

---

## License

Licensed under the **AI Stardew Valley Non-Commercial License (AINC-1.0)** — see [LICENSE](LICENSE) for full terms (the Chinese text in `LICENSE` is authoritative).

- **Permitted**: Personal play; reading, studying, and reviewing source code; private local modifications; unmodified, non-commercial redistribution of the release archive with attribution and license intact.
- **Prohibited**: Any commercial use (selling, paid access, ads, paid servers, bundling for monetization, donations/crowdfunding tied to the mod).
- **Requires Prior Written Permission**: Publicly distributing modified versions, forks, ports, or modpacks, or reusing this project's code/assets in other public projects. Contact the author via Nexus Mods (#41031) or GitHub Issues.
- **Third-Party Components**: SMAPI, Content Patcher, and third-party mods retain their own respective licenses.

---

## Credits

- **Pathoschild** — SMAPI, Content Patcher
- **Lucas Gatica** — AliveNpcs
- **ThaliaFawnheart** — *The Stardew Squad* (conceptual inspiration for companion following, chores, and mine combat; rewritten from scratch against our own interfaces)
- **Authors of TheLivingValley, Chirp Valley, and similar community projects**
- **All players and testers who helped test and refine this mod**

---

## Disclaimer

This mod is unofficial and not affiliated with ConcernedApe or *Stardew Valley*. *Stardew Valley* and its assets are copyright ConcernedApe. This mod is provided "as is" without warranty; users are solely responsible for their own AI API costs, keys, and data usage.
