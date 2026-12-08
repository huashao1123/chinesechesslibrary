# Xiangqi Little House — Offline Kids' Chinese Chess vs. AI

A **fully offline** Windows desktop client where children play Chinese chess (Xiangqi) against the computer. The app is named "象棋小馆" (Xiangqi Little House).

Stack: .NET 10 + Avalonia 12.2.1 + TKCode.Arc 1.3.2 + SQLite.

> Chinese version: [README.md](README.md)
> The only authoritative product spec is `docs/产品方案-离线人机象棋客户端.md` (docs are Chinese-only). `docs/archive/` holds superseded drafts — do not use them as a reference.

## 1. Current status

**M1–M3 are largely implemented.** All 4 projects build and the test suite is green. The core loop (play → review → mandatory rest) works end to end.

| Module | Status |
|---|---|
| Rules engine (move generation, end-of-game, FEN, Zobrist, repetition) | ✅ Done; perft 1–5 matches exactly |
| AI engine (4 difficulty levels, alpha-beta, human-blunder injection, mate solver) | ✅ Done |
| Game flow (click resolution, undo with reason, resume unfinished game, per-move persistence) | ✅ Done |
| SQLite persistence (migrations v1→v5, auto backup, export) | ✅ Done |
| Avalonia UI (7 screens S1–S7 + tray icon + theme switching) | ✅ Done |
| Review analysis (key-point selection, suggested move, categorized copy) | ✅ Done |
| Mate puzzles (28 mate-in-1 puzzles, star rating, tiered hints) | ✅ Done |
| Chinese voice cues (capture / check / win / lose) | ✅ Done |
| Plain move sound | ✅ Done (system beep) |
| Grow the puzzle bank to 40 | ⬜ Not done (28 today) |
| Transposition table, handicap/odds, growth summary | ⬜ Roadmap (M4/M5) |

## 2. Requirements

- **.NET SDK**: anything that can build `net10.0`. There is **no `global.json`** — the SDK is intentionally not pinned.
- Packages (Avalonia 12.2.1 family, TKCode.Arc 1.3.2, Microsoft.Data.Sqlite 10.0.15, CommunityToolkit.Mvvm 8.4.2, MSTest 4.2.3) are already in the local NuGet cache.
- Windows desktop only (audio via `winmm`/`kernel32` P/Invoke, single instance via a global named Mutex).
- ⚠️ A user-level `C:\Users\longhaihua\Directory.Build.props` forces TFM to net6.0 for projects under `C:`. This repo lives on `D:` and is unaffected; a throwaway probe project under `C:` needs an empty `Directory.Build.props` to cut the inheritance.

## 3. Build, test, run

**Always use `-c Release` for builds, tests and any performance claim.** The same suite is ~10× slower in Debug (perft(5) goes from 12 s to 115 s).

```powershell
# build the whole solution (~27 s)
dotnet build ChineseChess.slnx -c Release

# run tests (green suite, ~18 s)
dotnet test ChineseChess.slnx -c Release

# launch the client (single instance; a second launch raises the existing window)
dotnet run --project src/ChineseChess.App -c Release

# verify the puzzle bank (per puzzle: legal start / unique first move / solution exists / min plies / solution count)
dotnet run --project tools/PuzzleVerifier/PuzzleVerifier.csproj -c Release

# regenerate the puzzle bank
dotnet run --project tools/PuzzleVerifier/PuzzleVerifier.csproj -c Release -- --generate puzzles/builtin.json
```

`tools/PuzzleVerifier` is **not part of `ChineseChess.slnx`** and must be run on its own.

## 4. Layout

```
chinesechess/
├── ChineseChess.slnx            # 4 projects (.slnx, not .sln)
├── AGENTS.md                    # collaboration rules and known pitfalls (Chinese)
├── README.md / README.en.md
├── content/
│   ├── strings.json             # UI copy (hot-swappable)
│   └── templates.json           # review copy templates (hot-swappable)
├── puzzles/builtin.json         # built-in puzzle bank (read-only, ships with the app)
├── docs/                        # product spec / UI spec / Core contracts / test matrix / tech validation (Chinese)
│   ├── archive/                 # superseded drafts
│   └── assets/arc-verify/       # Arc control verification screenshots
├── src/
│   ├── ChineseChess.Core/       # rules + AI + domain types, ZERO NuGet packages
│   │   ├── Engine/              # Evaluation / AiLevel / Search / MateSolver
│   │   └── Analysis/            # ReviewAnalyzer
│   ├── ChineseChess.Storage/    # SQLite persistence, depends on Core
│   └── ChineseChess.App/        # Avalonia UI, depends on Core + Storage
│       ├── Views/  ViewModels/  Services/
│       └── Assets/              # tray icons + 4 Chinese voice wav files
├── tests/ChineseChess.Core.Tests/  # MSTest; references Core / Storage / App
└── tools/PuzzleVerifier/        # puzzle generation and verification CLI
```

The dependency direction must stay `App → Storage → Core`. **Core must not gain any package reference.**

## 5. Where data lives

- Database: `%LocalAppData%\ChineseChess\chess.db` (WAL, `foreign_keys=ON`, `busy_timeout=3000`)
- Auto backups: `%LocalAppData%\ChineseChess\backups\chess-YYYYMMDD-HHmm.db`, keeps the latest 3
- Hot-swappable content: `%LocalAppData%\ChineseChess\content\{strings,templates}.json` — written only when missing locally, then the local copy wins, so **you can edit these files to change copy**
- Puzzle bank: `%LocalAppData%\ChineseChess\puzzles\builtin.json` — compared byte-for-byte with the packaged version on every start and overwritten if different, so **local edits are discarded**
- Tray diagnostics log: `%LocalAppData%\ChineseChess\tray-diagnostics.log`
- Settings → "Export data" writes `chess-backup-YYYYMMDD-HHmm.db` to the desktop

If the database cannot be opened, the app falls back to a temp database and sets `DbAvailable=false`, which **blocks starting new games** so the rest lock cannot be bypassed.

## 6. Product facts (code is authoritative)

- **Four AI levels** are defined only in `src/ChineseChess.Core/Engine/AiLevel.cs`:

| Level | Depth | Noise | Blunder rate | Max blunder loss | Time limit |
|---|---|---|---|---|---|
| 小师弟 (Beginner) | 2 | 150 | 60% | 300 | 400 ms |
| 同班同学 (Classmate) | 3 | 90 | 35% | 220 | 800 ms |
| 大师兄 (Senior) | 5 | 40 | 15% | 160 | 1600 ms |
| 小棋王 (Master) | 6 | 0 | 0% | 0 | 2500 ms |

  `MinBlunderLoss` must stay 0, otherwise blunder injection silently stops working (when the loss exceeds the cap the candidate list is empty and the engine always plays the best move). The evaluation unit is called **厘兵**.
- **Board**: `sbyte[90]`, `index = row*9 + col`; **row 0 is Black's back rank, row 9 is Red's**; the sign is the color (positive Red, negative Black) and the absolute value is the piece type. Moves use in-place `MakeMove/UnmakeMove` — **never clone the board**.
- **End-of-game precedence**: no legal move (checkmate / stalemate — both are a loss in Xiangqi) → insufficient material → 120 plies without a capture → third repetition (perpetual check wins over plain repetition).
- **Undo**: 3 per game, a reason is mandatory (oversight / miscalculation / misclick), not available after the game ends.
- **Adaptive difficulty**: counts only complete games whose review was not skipped; 3 wins in a row with average blunders < 2 → move up one level and tell the player; 2 losses in a row → move down one level silently; a manual choice always wins.
- **Mandatory rest**: the first game is exempt; afterwards 10 games **or** 45 minutes of accumulated play → a 10-minute rest that cannot be skipped. Rest length is configurable in Settings (1–120 minutes).
- **Closing the window**: ask every time / quit / minimize to tray, and the choice is remembered.
- **Theme**: light / dark / follow system, built on Arc's theme mechanism without a custom resource dictionary.
- **Puzzles**: 28 mate-in-1 puzzles in 4 categories. Stars: used a hint or ≥2 mistakes → 1 star; 1 mistake → 2 stars; otherwise 3 stars.

## 7. Known pitfalls (full list in `AGENTS.md`)

- Arc 1.3.2 only supports `arc:SegmentedOption`; `<arc:SegmentedItem>` compiles but throws `MethodAccessException` at startup
- `arc:Countdown` hardcodes English unit labels → the rest countdown is a hand-drawn `TextBlock`
- The upstream README documents 1.3.3; `ArcAppearance` / `ArcAccentPreset` / `WithTheme` do not exist in 1.3.2
- Correct registration: `.UsePlatformDetect().UseArc(arc => arc.UseArcControls())`, and keep `<FluentTheme/>` in `App.axaml`
- XAML must set the Chinese font stack explicitly: `Microsoft YaHei UI, Microsoft YaHei, SimHei, Segoe UI`
- Use Arc design tokens for colors and spacing, never raw hex; no exclamation marks in UI copy
- `publish/**/*.app` in `.gitignore` fixes a historical bug — a bare `*.app` would also ignore the `src/ChineseChess.App` source directory

## 8. Docs index

| Document | Purpose |
|---|---|
| `docs/产品方案-离线人机象棋客户端.md` | Features, rules, data design, architecture, acceptance criteria |
| `docs/UI规格说明.md` | S1–S7 wireframes / copy / state tables; appendix B: verified Arc controls and pitfalls |
| `docs/Core接口契约.md` | Public Core type signatures and semantics |
| `docs/测试用例矩阵.md` | Rule case IDs (R/N/C/B/A/K/P/L/E), perft baselines, verification results |
| `docs/技术验证报告.md` | Step 0 smoke-test conclusions and remaining risks |
| `AGENTS.md` | Collaboration rules, build discipline, known pitfalls |

**Discipline**: when code and docs disagree, **the code wins** — and the docs get fixed.
