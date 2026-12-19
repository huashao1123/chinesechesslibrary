# AGENTS.md — 少儿中国象棋（离线人机对战客户端）

Windows 桌面、纯离线的儿童中国象棋人机对弈客户端。.NET 10 + Avalonia 12.2.1 + TKCode.Arc 1.3.2 + SQLite。
面向儿童用户：界面文案、难度档位、强制休息等都属于**产品口径**，改代码前先看 docs。

## 1. 仓库结构

```
ChineseChess.slnx            # 4 个项目（.slnx 新格式，不是 .sln）
src/ChineseChess.Core        # 规则引擎 + AI + 领域类型，**零 NuGet 包引用**
src/ChineseChess.Storage     # SQLite 持久化（Microsoft.Data.Sqlite 10.0.15），依赖 Core
src/ChineseChess.App         # Avalonia UI（Avalonia.Desktop/Themes.Fluent/Fonts.Inter + TKCode.Arc + CommunityToolkit.Mvvm）
tests/ChineseChess.Core.Tests# MSTest 4.2.3，测试全绿；同时引用 Core/Storage/App
tools/PuzzleVerifier         # 杀法题库生成/校验 CLI，**不在 slnx 内**，需单独 run
content/  puzzles/           # JSON 资源，由 App 以 AvaloniaResource 链入
docs/                        # 产品方案、UI 规格、Core 契约、测试矩阵、技术验证报告；archive/ 为作废旧稿
```

依赖方向必须是 `App -> Storage -> Core`。**Core 不允许加任何包引用**（它要保持可单测、可移植、无第三方依赖）。

## 2. 构建与验证

**所有构建、测试、性能判断一律用 `-c Release`。** Debug 下同套测试慢约 10 倍（perft(5) 从 12 s 变成 115 s）。

```powershell
dotnet build ChineseChess.slnx -c Release      # 约 27 s（首次还原后）
dotnet test  ChineseChess.slnx -c Release      # 测试全绿（约 18 s）
dotnet run --project src/ChineseChess.App -c Release                       # 启动窗口（单实例）
dotnet run --project tools/PuzzleVerifier/PuzzleVerifier.csproj -c Release -- --generate puzzles/builtin.json
```

- 本机装了 SDK 5/6/9/10/11，仓库**没有 global.json**；任一能编译 `net10.0` 的 SDK 都可以，别顺手加 global.json 锁版本（会破坏别人的环境）。
- 冒烟验证 UI 时用 `--no-build` 配合超时，避免重复编译。
- 「构建通过」不等于「运行正常」：Arc 有多个编译能过、启动才炸的坑（见第 4 节）。

## 3. 硬性口径（以代码为准，不要照抄文档）

- **AI 难度参数只认 `src/ChineseChess.Core/Engine/AiLevel.cs`**，文档/注释与代码冲突时以代码为准。
  四档：小师弟(深度2/噪声150/失误60%/上限300/400ms)、同班同学(3/90/35%/220/800ms)、大师兄(5/40/15%/160/1600ms)、小棋王(6/0/0%/0/2500ms)。`MinBlunderLoss` 必须为 0，否则失误注入会失效。
- 评估分单位叫**厘兵**。
- 棋盘：`sbyte[90]`，`index = row*9 + col`；**row 0 是黑方底线，row 9 是红方底线**；符号即颜色（正红负黑），绝对值即棋种。
- 走子用 `MakeMove/UnmakeMove` 原地回退，**不克隆棋盘**——这是 perft 性能的前提，别为了“代码干净”改成克隆。
- 困毙与将死在中国象棋里都判负，搜索里 `moves.Count == 0` 一律按输处理。测试断言“请将死”会失败。
- 强制休息：**一次连续使用**（离开 ≤30 分钟且同一自然日）内累计 10 局或 45 分钟 → 休息 10 分钟。
  休息时长可在设置页改 5/10/15 分钟（长按 3 秒 + 二次确认）。不足 10 手的短局只累计时长、不计局数，也不消耗首局豁免。
- **「返回主页」不结束对局**：对局原样保留（库里仍是 `result=0`），首页可「继续上次对局」；想放弃用「认输」。
  以前是「≥10 手记认输、<10 手删局」，孩子一点返回主页棋就回不来了——不要再改回去。
  有未下完的局时首页可「换个对手」，但必须先确认；确认后旧局按手数结算（≥10 手记认输、<10 手不留记录），再判断是否休息。
- **对局在线时长必须跨「返回 → 继续」接续**：计时器只在内存里，每局的实际秒数按对局 id 存在 `settings` 表
  （`game_played_seconds:<id>`）。不接上就能靠「下几手 → 返回 → 继续」绕过 45 分钟休息阈值。
  该值只增不减；对局结算后必须删掉这条记录（`SettingsRepository.Remove`），不留孤儿。
- **协议和棋是产品口径，不是规则**：`GameSession.DrawBalanceLimit = 300`（厘兵，闭区间）。双方静态评估差 ≤ 300 才允许和棋，
  被拒绝时对局完全不变。中国象棋的协议和棋本是双方同意即可、无客观标准，这个阈值是防止孩子逆风时点和棋逃掉。
  **和棋算一局**：休息累计不看 `IsComplete`，任意手数的和棋都计局数；`IsComplete`（≥10 手）只管难度自适应窗口。
- **点对方棋子的判定顺序不可调换**：`BoardClickResolver.Resolve` 里落子判定必须先于 `Inspect`——
  已选中己方子时点**可吃**的对方子必须是吃子，顺序反了所有吃子着法都走不出来。
  查看落点放 `BoardRenderState.InspectTargets`，**不能并入** `LegalTargets`，否则点查看落点会被判成落子。
  默认重载 `allowInspect: false`，闯关与复盘重下不启用查看。
- 从数据库加载棋谱时，`MoveRecord.Mover` 必须用 `ply % 2 == 0 ? Side.Red : Side.Black` 推导（当前所有对局红先）。
  **绝不能写 `(Side)(ply % 2)`**：`Side` 是 Red=1/Black=-1/None=0，偶数手会变成 None、黑方永不出现，
  复盘会把 AI 的着法当成玩家的、执黑玩家关键点恒为 0。

## 4. 已知坑（踩过的，别重踩）

- **Arc 1.3.2**：
  - 只能用 `arc:SegmentedOption`，`<arc:SegmentedItem>` 编译通过但启动抛 `MethodAccessException`。
  - `arc:Countdown` 单位标签硬编码英文，改用自绘 `TextBlock`。
  - 官方 README 是 1.3.3 的，`ArcAppearance` / `ArcAccentPreset` / `WithTheme` 在 1.3.2 不存在。
  - 正确注册：`.UsePlatformDetect().UseArc(arc => arc.UseArcControls())`，不写 `WithTheme`/`StyleInclude`；`App.axaml` 保留 `<FluentTheme/>` 供原生控件。
  - Arc 没有通用 List，列表用原生 `ListBox`；`arc:Popover` 渲染在独立 PopupRoot，不会被截进分享图。
- **XAML 必须显式设中文字体栈** `Microsoft YaHei UI, Microsoft YaHei, SimHei, Segoe UI`（Arc 的 Geist 不含中文字形）。
- 颜色/间距用 Arc 设计令牌，**不写十六进制**；文案不用感叹号。
- **`C:\Users\longhaihua\Directory.Build.props` 会把 `C:` 下的临时工程 TFM 锁成 net6.0**。本仓库在 `D:` 不受影响；若在 `C:` 临时目录建探针工程，必须放一个空 `Directory.Build.props` 截断继承。
- **`.gitignore` 里有 `publish/**/*.app`**：历史上裸写 `*.app` 把 `src/ChineseChess.App` 整个源码目录忽略掉了，已修。改动 .gitignore 时先确认不会再次误伤源码目录。
- 测试项目模板生成的 `UnitTest1.cs` / `Test1.cs` 要删，否则重复定义编译失败。
- 性能结论必须有“故意做错”的对照组，否则不知道测量仪器是否在工作。

## 5. 修改代码时的约定

- 先读 docs 对应章节再动手；`docs/archive/` 是作废稿，**不要当依据**。
- 最小改动、保持现有命名与分层；不新增依赖（尤其 Core）。
- 涉及数据库 schema、迁移、发布配置、认证/支付类逻辑的改动，**必须先跟用户确认**。
- 改了 Core 公共签名，同步更新 `docs/Core接口契约.md`；改了界面，同步 `docs/UI规格说明.md`；改了 AI 参数或规则，同步 `docs/测试用例矩阵.md`。
- 新增规则/引擎逻辑必须配测试，测试按 `docs/测试用例矩阵.md` 的编号体系（R/N/C/B/A/K/P/L/E）归类。
- **VM 层测试断言文案时与 `content.Get(key)` 比，不要写死中文、也不要写死 key。** 测试宿主没有 Avalonia `AssetLoader`，
  `ContentProvider` 读不到嵌入资源，字典只来自本机 `%LocalAppData%` 的本地副本：旧 key 返回中文、新 key 回退成 key，
  结果取决于这台机器的副本版本。写死任何一边都会让测试依赖机器状态。
- **制造「落库失败」用 SQLite 触发器 `RAISE(ABORT, …)`，不要用独占锁**：`BEGIN EXCLUSIVE` 会让 `Db.Open()` 的 PRAGMA 重试约 31 秒。
- **README.md 以第 1 节状态表为准**（当前已同步到第二期：40 关题库、推演、成长总结）。改功能时顺手更新状态表与路线图，路线图条目要按代码核实，不要把「未做」写成「已完成」。
- 提交信息沿用现有风格：`feat: …` / `fix: …`，中文描述。

## 6. 常见任务入口

| 任务 | 从哪里看 |
|---|---|
| 规则/走法/胜负 | `src/ChineseChess.Core/{MoveGenerator,Referee,RuleContext,RepetitionTracker,Zobrist}.cs` |
| AI 搜索与难度 | `src/ChineseChess.Core/Engine/{Search,Evaluation,AiLevel,MateSolver}.cs` |
| 复盘分析 | `src/ChineseChess.Core/Analysis/ReviewAnalyzer.cs` |
| 对局流程/点击解析 | `src/ChineseChess.Core/{GameSession,BoardClickResolver,PuzzleSession}.cs` |
| 持久化/迁移/备份 | `src/ChineseChess.Storage/{Migrations,GameRepository,PuzzleRepository,BackupService,RestStateStore}.cs` |
| 界面与交互 | `src/ChineseChess.App/{Views,ViewModels,Services}` |
| 题库生成校验 | `tools/PuzzleVerifier/{Program,Generator}.cs` |
