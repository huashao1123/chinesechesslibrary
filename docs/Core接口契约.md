# Core 接口契约

> 版本：v1.1　日期：2026-12-19（第三期：补录 §9.1 协议和棋 / 查看对方走法，修正 `GameEndReason` 漏写的 `LongCheck` 与 `Referee.Evaluate` 的 `RuleContext` 重载）
> 范围：`ChineseChess.Core` 对外公开的类型与方法。**只写签名与语义，不写实现细节。**
> 用途：`App`（UI）与 `Core`（规则/引擎/存储）是两条线，签名是唯一对接点。先定签名，两边才能并行。

---

## 0. 约定

| 项 | 约定 |
|---|---|
| 命名空间 | **根命名空间 `ChineseChess.Core`**（与 `Board` / `Referee` 等一致），搜索相关三类型放子命名空间 **`ChineseChess.Core.Engine`**（`Evaluation` / `AiLevel` / `Search`）。不新造其他子命名空间 |
| 坐标 | `index = row * 9 + col`，row 0 = 黑方底线，row 9 = 红方底线 |
| 线程 | 所有类型**非线程安全**。一个对局一个 `Board` 实例，跨线程需自行加锁 |
| 可变性 | `Board` 可变（走子/撤销）；`Move` / `GameStatus` 是 `readonly struct` |
| 异常 | 只在**参数非法**时抛（FEN 格式错、深度为负），正常对局流程不抛 |
| 依赖 | **不得引用 Avalonia / SQLite**。规则层必须能脱离 UI 单测 |

---

## 1. 基础类型

### 1.1 `PieceType`（enum）

```csharp
public enum PieceType { None = 0, King = 1, Advisor = 2, Bishop = 3, Knight = 4, Rook = 5, Cannon = 6, Pawn = 7 }
```

数值与棋盘元素绝对值一致。**不要改数值**——棋盘数组、FEN、存档都依赖它。

### 1.2 `Side`（enum）

```csharp
public enum Side { None = 0, Red = 1, Black = -1 }
```

红为正、黑为负，与棋盘元素符号一致。

### 1.3 `Piece`（static）

```csharp
public static PieceType TypeOf(sbyte value);        // 取棋种，忽略颜色
public static Side      SideOf(sbyte value);        // 取颜色，空格返回 None
public static Side      Opponent(Side side);        // 对方
public static sbyte     Encode(Side side, PieceType type);  // 编码成棋盘值
public static string    NameOf(sbyte value);        // 中文名，测试/日志用
```

### 1.4 `Move`（readonly record struct）

```csharp
public readonly record struct Move(byte From, byte To);

public static Move Create(int fromRow, int fromCol, int toRow, int toCol);
public int FromRow { get; }  public int FromCol { get; }
public int ToRow   { get; }  public int ToCol   { get; }
public override string ToString();   // "e9e8" 形式
```

### 1.5 `MoveRecord`（readonly record struct，棋谱中的一手）

```csharp
public readonly record struct MoveRecord(
    int Ply,
    Move Move,
    sbyte Captured,       // 被吃子的棋盘编码（带符号，正红负黑）；0 = 未吃子
    bool IsCheck,
    int EvalBeforeCp,     // 走子前评估（厘兵，红方视角）
    int EvalAfterCp,      // 走子后评估（厘兵，红方视角）
    Side Mover = Side.Red);   // 走出这一手的一方
```

**契约**
- `Mover` 是**走子方**，由 `GameSession.ApplyMove` 写入；吃子归属、复盘筛选「玩家的手」都必须按 `Mover` 判定，
  **不能按 `Captured` 的符号**推断——玩家执黑时吃到的是红子（正数），按符号必然判反。
- 第 7 参带默认值 `Side.Red`：旧 6 参调用（测试、旧棋谱加载）不受影响。
- 从数据库加载时按 `ply % 2`（初始红先）兜底填充 `Mover`；`moves.captured` 解析失败按 0 处理，不让单条坏数据炸掉整盘棋谱。
- `HalfmoveClock` 只在**吃子**时归零（兵动不归零），与 `GameEndReason.SixtyMoves` 的 120 ply 口径一致。

---

## 2. 棋盘

### 2.1 `Board`

```csharp
public sealed class Board
{
    public const int Cols = 9;
    public const int Rows = 10;
    public const int Size = 90;

    public Board();                                  // 空盘
    public static Board CreateInitial();             // 初始局面

    public sbyte this[int index] { get; set; }       // 按一维索引
    public sbyte this[int row, int col] { get; set; }

    public static int  Index(int row, int col);
    public static int  RowOf(int index);
    public static int  ColOf(int index);
    public static bool InBoard(int row, int col);
    public static bool InPalace(Side side, int row, int col);
    public static bool HasCrossedRiver(Side side, int row);

    public Board Clone();
    public void  Clear();
    public string ToAscii();                         // 10 行文本，调试/测试用
}
```

**语义要点**
- `InPalace` 对红方返回 `row 7..9 && col 3..5`，黑方 `row 0..2 && col 3..5`
- `HasCrossedRiver` 红方 `row <= 4`、黑方 `row >= 5`。**传棋子自身所在行**，不是目标格

---

## 3. 走法生成（核心）

### 3.1 `MoveGenerator`（static）

```csharp
// 主入口：生成合法走法（已过滤「走后被将军」与对脸将）
public static void GenerateLegalMoves(Board board, Side side, List<Move> moves);

// 伪合法走法（不检查将军），仅测试/调试
public static void GeneratePseudoMoves(Board board, Side side, List<Move> moves);

// 落子 / 撤销，返回/接收被吃的子（0 表示空）
public static sbyte MakeMove(Board board, Move move);
public static void  UnmakeMove(Board board, Move move, sbyte captured);

// 将军判定
public static bool IsInCheck(Board board, Side side);          // 将不存在时返回 true
public static bool IsAttacked(Board board, int index, Side bySide);
public static int  FindKing(Board board, Side side);           // 找不到返回 -1
```

**契约**
- `GenerateLegalMoves` 会**先清空** `moves`，调用方可以复用一个 `List<Move>`
- `MakeMove` / `UnmakeMove` **必须成对**。`perft` 后棋盘应完全复原（有单测守护）
- `IsInCheck` 包含**对脸将**判定——这是中国象棋特有规则，别漏

**性能基线（Debug，本机）**：约 1.2 Mnps（perft 口径，含合法性过滤）。

---

## 4. 终局判定

```csharp
public enum GameResult { Ongoing = 0, RedWin = 1, BlackWin = 2, Draw = 3 }

public enum GameEndReason
{
    None = 0, Checkmate = 1, Stalemate = 2, Resign = 3,
    DrawAgreed = 4, Repetition = 5, SixtyMoves = 6, InsufficientMaterial = 7, LongCheck = 8
}

public readonly record struct GameStatus(GameResult Result, GameEndReason Reason)
{
    public bool IsOver { get; }
}

public static class Referee
{
    public static GameStatus Evaluate(Board board, Side sideToMove);
    public static GameStatus Evaluate(Board board, Side sideToMove, in RuleContext ctx);   // 完整 6 类终局
    public static bool IsInsufficientMaterial(Board board);
}
```

> `LongCheck`（长将判负）与带 `RuleContext` 的重载在 M1 已实现（E4），此处补录；之前漏写。
> `DrawAgreed` 由 `GameSession.OfferDraw` 产生，见 §9.1。

**契约**
- `Evaluate` 只在**该方无合法走法**时返回非 Ongoing；有走法一律 Ongoing
- 将死与困毙**都判该方负**（中国象棋规则，不同于国象的困毙和棋），用 `Reason` 区分以便文案
- 长将、三次重复、120 ply 无吃子、子力不足四类终局**为 M1 必做**（测试用例矩阵 E3–E6），通过 `Referee.Evaluate(board, side, in RuleContext)` 扩展判定；`RuleContext`（`SideToMove` / `HalfmoveClock` / `FullmoveNumber` / 重复表 / Zobrist 键）与 `RepetitionTracker` 提供局面哈希与计数，长将判负优先于重复判和。两参重载保留，语义不变

---

## 5. FEN

```csharp
public static class Fen
{
    public const string Initial;                             // 初始局面 FEN

    public static Board Parse(string fen);                   // 格式错抛 FormatException
    public static Side  ParseSideToMove(string fen);         // "w"→Red，"b"→Black，缺省 Red
    public static string ToFen(Board board, Side sideToMove = Side.Red);   // 旧 2 参重载，保留兼容

    // M1 新增：完整 6 段 FEN（含 halfmove/fullmove）
    public static FenPosition ParseFull(string fen);         // 非法抛 FormatException
    public static string ToFen(Board board, Side sideToMove, int halfmoveClock, int fullmoveNumber);
}

public readonly record struct FenPosition(
    Board Board, Side SideToMove, int HalfmoveClock, int FullmoveNumber);
```

**契约**
- 10 行、9 列，行从黑方底线开始
- 字母：`K` 帅/将、`A` 仕/士、`E`/`B` 相/象、`H`/`N` 马、`R` 车、`C` 炮、`P` 兵/卒；大写红、小写黑
- `ToFen` 恒输出 `E`（不输出 `B`），保证往返一致
- `ParseFull` 解析 6 段（缺 side/half/full 段给默认值 `w / 0 / 1`），校验 10×9、未知字母、双方各一将，非法一律 `FormatException`
- `ToFen(board, side, half, full)` 真实输出 `w/b - - <half> <full>`；`half` = 无吃子半回合数，`full` = 完整回合数

**`Notation`（ICCS ↔ Move）接口预告（M1 补，记谱用）**

```csharp
public static class Notation
{
    public static bool TryParseIccs(string iccs, out Move move);  // 严格 a0..i9 ×2
    public static Move  ParseIccs(string iccs);                  // 非法抛 FormatException
    public static string ToIccs(Move move);                      // 与 Move.ToString() 一致
    public static string MovesToIccs(IEnumerable<Move> moves);   // 空格分隔
    public static List<Move> ParseIccsSequence(string s);
}
```

列 `a–i`、行 `0–9`，row 0 = 黑方底线；`Move.ToString()` 即 ICCS（如 `h2e2`）。

---

## 6. perft（测试基础设施）

```csharp
public static class Perft
{
    public static long Count(Board board, Side side, int depth);
    public static List<(Move Move, long Nodes)> Divide(Board board, Side side, int depth);
}
```

**契约**
- `Count` 统计的是**合法走法**（不是伪合法），depth 1 = 当前走法数
- `Divide` 用于 perft 不匹配时逐根定位，输出每个根走法的子节点数

**已通过的基准**（`Chess Programming Wiki`）：

| 局面 | depth 1 | 2 | 3 | 4 | 5 |
|---|---|---|---|---|---|
| 初始局面 | 44 | 1,920 | 79,666 | 3,290,240 | 133,312,995 |
| Position 2（中局） | 38 | 1,128 | 43,929 | 1,339,047 | — |

---

## 7. AI 引擎

### 7.1 `Evaluation`（static）

```csharp
public static class Evaluation
{
    public const int KingValue = 10_000;
    public static int Evaluate(Board board, Side side);   // 走子方视角，正数占优
    public static int ValueOf(PieceType type);            // 子力价值，走法排序用
}
```

评估 = 子力价值 + 位置价值（兵过河、马炮车的中心度）。**不追求精度**——决定棋力的是搜索深度和失误注入，不是 PST 的精细度。

### 7.2 `AiLevel`（record）

```csharp
public sealed record AiLevel(
    string Name, int MaxDepth, int Noise,
    double BlunderRate, int MinBlunderLoss, int MaxBlunderLoss, int TimeLimitMs)
{
    public static readonly AiLevel Beginner, Classmate, Senior, Master;
    public static readonly AiLevel[] All;
    public static AiLevel FromIndex(int index);
}
```

| 档位 | 深度 | 噪声 | 失误率 | 失误区间 | 时限 | 实测（Release，初始局面） |
|---|---|---|---|---|---|---|
| 小师弟 | 2 | 150 | 60% | 0–300 | 400 ms | 90 ms / 深度 2 |
| 同班同学 | 3 | 90 | 35% | 0–220 | 800 ms | 300 ms / 深度 3 |
| 大师兄 | 5 | 40 | 15% | 0–160 | 1600 ms | 1600 ms / 深度 5（到点返回，`TimedOut=true` 正常） |
| 小棋王 | 6 | 0 | 0% | — | 2500 ms | 2500 ms / 深度 6（`TimedOut=true` 正常） |

> **参数以 `AiLevel.cs` 为准**（本表逐字段一致）；验收 L3 单步 ≤1.6 s、低端设备 ≤2.5 s（见产品方案 §8.7 / §9 M1#4 / 附录 B）。`MaxDepth` 是上限，时限内搜不完即返回已完成深度的着法，不视为失败。

**失误区间的语义（设计要点）**
- **上限**（300 / 220 / 160）防止白送大子——车值 900，超过上限的走法不会被选中
- **下限为 0**：允许「错失吃子」这类人类常见失误。最初设成 60 时，L1 在「白吃一个车」的局面下永远不走错，因为损失 900 超出了区间，等于失误注入失效

### 7.3 `Search` / `IEngine`

```csharp
public interface IEngine
{
    SearchResult FindBestMove(Board board, Side side, AiLevel level, CancellationToken ct = default);
    Task<SearchResult> FindBestMoveAsync(Board board, Side side, AiLevel level, CancellationToken ct = default);
}

public sealed class Search : IEngine
{
    public const int MateScore = 30_000;
    public Search(int? seed = null);   // 固定种子让失误注入可复现（测试用）
}

public sealed class SearchResult
{
    public Move BestMove { get; init; }
    public int Score { get; init; }
    public int Depth { get; init; }          // 最后**完成**的深度
    public long Nodes { get; init; }
    public TimeSpan Elapsed { get; init; }
    public IReadOnlyList<ScoredMove> RootMoves { get; init; }
    public bool TimedOut { get; init; }
}
```

**契约**
- `FindBestMove` 内部克隆棋盘，**不修改调用方**（有单测守护）
- CPU 密集，**UI 线程必须用 `FindBestMoveAsync`**
- `TimedOut = true` 是**正常行为**：时间到了返回已完成深度的最优解，不是错误
- 无合法走法时返回 `BestMove = default`、`Score = -MateScore`
- **困毙与将死同分**（都是 MateScore）——中国象棋两者都判负，用 `Referee.Evaluate` 的 `Reason` 区分文案

**三个必须有的搜索组件**（少一个 AI 就会显得蠢）**

1. **静态搜索（quiescence）**：不做的话搜索边界吃子后不继续算，会以为赚了实际被反杀——「水平线效应」。
2. **MVV-LVA 排序**：alpha-beta 的效率完全取决于先搜哪个。
3. **迭代加深**：浅层结果给深层定序，且超时能安全返回已完成深度的结果。

**路径重复与长将（搜索内）**
- `SearchContext` 维护从根到当前节点的局面键栈 `PathKeys`（Zobrist 键**含走子方**）与每手是否将军 `PathChecks`。
- 走出**已在路径上出现**的局面时不再展开子树：若从上次出现到现在本方每一手都在将军 → 判长将 `-MateScore + ply`；否则按和棋分 `0`。
  目的是避免 AI 为了躲坏局面在两个位置间无限来回，也避免长将循环把搜索时间耗光。
- 根节点在 `FindBestMove` 中压入起点键；每走一手压入、回退时弹出。Quiescence 不参与路径重复判定（只延伸吃子，深度有限）。

**热路径缓冲**：每层一个 `List<Move>`（`MoveBuffers[32]`）与静态搜索的两个缓冲（`QuiBuffer` / `QuiCaptures`）都在 `SearchContext` 内预分配，
搜索节点上不再 `new List<Move>`。`Referee` / `MateSolver` / `MoveGenerator` 的外部调用方仍可传自己的 list。

**根节点窗口的选择**（踩过的坑）
需要失误注入的档位（L1–L3）根节点用**全窗口**，才能拿到每个走法的精确分数；L4 用正常 alpha 剪枝。
最初所有档位都用全窗口，44 个根走法各搜一遍，L3/L4 卡在深度 4 上不去。

**性能基线（Release）**：初始局面约 76 万节点/秒。深度 4 约 1.6 s，深度 5 约 2.5 s。
比 perft 的 10.77 Mnps 低一个数量级——搜索每层要生成走法 + 排序 + 评估，比单纯计数重得多。**置换表留到 M4**，M1 的 1.6–2.5 秒思考时间对儿童产品可接受。

---

### 7.4 `AppStateMachine`

```csharp
public sealed class AppStateMachine
{
    public AppState Current { get; }
    public bool CanStartNewGame { get; }        // 仅 Idle
    public AppState TransitionTo(AppState next); // 非法转移抛 InvalidOperationException
    public bool TryExitGame();                   // Playing → Idle；非 Playing 返回 false
    public void ResetToIdle();                   // 仅启动 / 异常恢复
}
```

**合法转移**：`Idle → Playing`、`Playing → Reviewing`、`Playing → Idle`（**新增**，短局中途退出）、`Reviewing → Resting`、`Resting → Idle`。
`Reviewing` 不能直接回 `Idle`；`Playing` 不能直接到 `Resting`。

---

## 8. 存储版本（`Migrations`）

- `Migrations.CurrentVersion = 4`，`PRAGMA user_version` 单调递增：0→1→2→3→4。
- **库版本高于程序时拒绝启动**（抛 `InvalidOperationException`），避免旧代码在新 schema 上写脏数据。
- v4 只加索引：`idx_undo_game(game_id)`、`idx_attempts_puzzle(puzzle_id)`。不删表、不删列。
- `Db.DatabasePath` 是**实例**属性（活动库真实路径，供备份守卫用）；静态默认路径改名为 `Db.DefaultDatabasePath`。
- `BackupService.Export(path)` 拒绝写入活动库与自动备份目录（`VACUUM INTO` 会先删目标）；`AutoBackup` 走内部的 `ExportCore`，不受守卫拦截。

---

## 9. 尚未定义（M1 后续补）

以下接口**在 M1 中段接线时定稿，以开发计划为准**（见 `C:\Users\longhaihua\.claude\plans\ask-you-question-cuddly-nest.md` 第四节 WP-3 / WP-4 与第五节 M2-1）；本文只保留意图，不写死签名，避免过度设计：

| 类型 | 何时需要 |
|---|---|
| `GameSession`（对局状态机：走子、悔棋、终局、悔棋归因） | **M1 中段接线时定，见开发计划 WP-3** |
| `GameRecord`（棋谱：走法序列 + 结果 + 时间） | **M1 中段接线时定，见开发计划 WP-3 / WP-4** |
| `IReviewAnalyzer`（复盘分析：关键点、错误分类、话术） | **M1 中段接线时定，见开发计划 M2-1**（M2 实现） |

**一条纪律**：`Core` 里的类型一旦被 `App` 引用，改签名就要两边改。所以上述类型**等 M1 真正接线时按开发计划定稿**；定稿后须同步本契约与 App 两侧。

### 9.1 协议和棋与查看对方走法（第三期，已定稿）

`GameSession` 早已落地（走子 / 悔棋 / 认输 / 断点续局），不再属于「尚未定义」。本节只补录第三期新增的成员。

```csharp
public sealed class GameSession
{
    public const int DrawBalanceLimit = 300;            // 厘兵

    public enum DrawOfferResult { Accepted, Declined, NotApplicable }

    bool IsDrawOfferAllowed { get; }                    // !IsOver && |Evaluate(Red)| <= DrawBalanceLimit
    DrawOfferResult OfferDraw();
}
```

**契约**
- `IsDrawOfferAllowed` 是**产品口径**而不是规则：中国象棋的协议和棋本是双方同意即可、没有客观标准。这里用「双方静态评估差 ≤ 300 厘兵（约一匹马）」作为 AI 同意与否的依据，避免孩子一逆风就点和棋逃掉。阈值是闭区间（300 允许、400 拒绝）。
- 均衡判定按**红方视角取绝对值**，与玩家执哪方无关：红方占优 400 时，执红与执黑都不允许和棋。
- `OfferDraw()`：局面均衡 → `Accepted`，`Status = (Draw, DrawAgreed)`；不均衡 → `Declined`，**对局状态完全不变**；已终局 → `NotApplicable`，不覆盖已有的终局原因。
- 协议和棋不需要数据库改动：`games.result = 3`、`end_reason = "draw_agreed"`，映射早已预留。
- 「和棋也算一局」：休息累计走 `MainViewModel.SettleGame(completed: true)`，**不看 `IsComplete`**，所以任意手数的和棋都计一局。`IsComplete`（≥10 手）只影响难度自适应窗口——短和棋不进窗口，这与「不足 10 手不算完整对局」的既有口径一致。

```csharp
public enum BoardClickAction { Move, Select, Deselect, Inspect, Rejected }

public static class BoardClickResolver
{
    // 默认重载：allowInspect = false，闯关 / 复盘重下保持原行为（点对方棋子 → Rejected）
    public static BoardClickResult Resolve(Board board, Side side, int selected, ReadOnlySpan<int> legalTargets, int index);
    public static BoardClickResult Resolve(Board board, Side side, int selected, ReadOnlySpan<int> legalTargets, int index, bool allowInspect);
}
```

**契约**
- 判定顺序不可调换：**落子 → 取消 / 切换 → 查看对方 → 拒绝**。`Inspect` 必须排在落子之后：已选中己方棋子时，点**可吃**的对方子仍返回 `Move`；只有**吃不到**的对方子才返回 `Inspect`。顺序反了会让所有吃子着法都走不出来。
- `Inspect` 的 `LegalTargets` 是**对方自己走**的合法落点，`Move` 恒为 `null`。调用方只用于显示，**绝不能**把它并入玩家的落点集合，否则下一次点击会被判成落子（`BoardRenderState.InspectTargets` 与 `LegalTargets` 是两个独立字段，就是这个原因）。
- `allowInspect` 默认 `false`：闯关与复盘「我来试试」要求孩子自己算，不启用查看。

### 复盘分析口径（已定稿）

`ReviewAnalyzer.Analyze(GameRecord, AnalysisOptions, CancellationToken, Action<int,int>?)`：

- **逐手精确搜索**，不再使用落库的静态评估分差。对玩家的每一手，在走子前局面用固定深度、全窗口搜索求「最佳着法分」，再单独搜索「实际着法分」，二者之差（走子方视角，单位厘兵）即决策损失。
- `AnalysisOptions(Seed = 20261203, Depth = 4, BlunderThresholdCp = 200)`：损失 **≥ 200 厘兵**才记为失误。
- 最多取 3 个关键点（相邻 3 手合并、输局强制含崩盘手）。
- 错误分类优先级：`MissMate`（漏杀：最佳着法走完对方无合法着法，**将死与困毙都算**）→ `HangPiece`（送子：走后该子被对方白吃）→ `MissCapture`（漏吃：最佳着法净得 ≥ 阈值）→ `Generic`。
- 棋谱含非法着法时跳过该手，不让整盘复盘失败；只有唯一合法着法时损失记 0。
- `GameRecord.InitialFen`：复盘与回放重放的起点；为 null 时按标准初始局面。

**结果映射约定**（定稿时遵守）：`GameResult` 按颜色（`RedWin/BlackWin/Draw`），`games.result` 按玩家（1 胜 / 2 负 / 3 和）；玩家执黑时反转，由 `GameResultMapper.ToPlayerResult(status, playerSide)` 转换。
