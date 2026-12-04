# 少儿中国象棋 · 离线人机对战客户端

Windows 桌面、纯离线的儿童中国象棋人机对弈客户端。当前处于 **M1 开工前**：规则引擎与 AI 已落地并有完整 perft / 单测证据，App（Avalonia UI）、SQLite 存储、复盘与闯关尚未实现。

> 产品方案（唯一有效稿）：`docs/产品方案-离线人机象棋客户端.md`
> 开发计划：`C:\Users\longhaihua\.claude\plans\ask-you-question-cuddly-nest.md`（Phase 0 文档口径整理已完成）

## 仓库现状

- `ChineseChess.slnx` 当前 **2 个项目**：`src/ChineseChess.Core`（net10.0，零包引用）与 `tests/ChineseChess.Core.Tests`（MSTest）。
- `ChineseChess.Core` 已实现：`Board` / `Piece` / `Move` / `MoveGenerator` / `Fen` / `Perft` / `Referee` / `Zobrist` / `RepetitionTracker` / `RuleContext`，以及 `Engine/{Evaluation,AiLevel,Search}`。
- 验证基线：`dotnet test -c Release` **41 个测试全通过**（约 13 s）；perft 初始局面 1–5 = 44 / 1,920 / 79,666 / 3,290,240 / 133,312,995，Position 2 1–4 = 38 / 1,128 / 43,929 / 1,339,047，全部精确匹配。
- **尚未实现**：`src/ChineseChess.App`（UI）、`src/ChineseChess.Storage`（SQLite）、复盘三屏、回放、棋谱列表、杀法闯关、内容文件（`content/`、`puzzles/`）、音效。按开发计划 M1–M3 依次补齐；**Phase 0 只改文档，不动代码**。
- 仓库已初始化 git（含 `.gitignore`：`bin/ obj/ *.user` 等）。

## 环境要求

- SDK：**.NET 10**。本机默认 `dotnet` 为 11.0.100，另装 10.0.102；仓库**没有 `global.json`，不锁 SDK**，用任一能编译 net10.0 的 SDK 即可。
- 依赖包（Avalonia 12.2.1、Avalonia.Desktop 12.2.1、TKCode.Arc 1.3.2、Microsoft.Data.Sqlite 10.0.15、CommunityToolkit.Mvvm 8.4.2）已在本机 NuGet 缓存中。
- 注意：`C:\Users\longhaihua\Directory.Build.props` 会把 `C:` 下的临时工程 TFM 强制为 net6.0；产品工程位于 `D:`，不受影响。

## 构建与测试

**一切性能判断与验收必须在 Release 下做**（Debug 同套测试约 2 m 3 s，perft(5) 会严重拖慢；Release 约 13 s）。

```bash
# 构建（全解决方案）
dotnet build ChineseChess.slnx -c Release

# 测试
dotnet test ChineseChess.slnx -c Release
```

## 目录结构

```
chinesechess/
├── ChineseChess.slnx
├── README.md
├── docs/
│   ├── 产品方案-离线人机象棋客户端.md   # 唯一有效产品方案
│   ├── UI规格说明.md                    # S1–S7 界面规格 + Arc 控件坑
│   ├── Core接口契约.md                  # Core 对外签名
│   ├── 测试用例矩阵.md                  # 规则引擎验收清单
│   ├── 技术验证报告.md                  # Step 0 冒烟结论
│   ├── archive/                         # 旧版方案归档（非有效稿）
│   └── assets/                          # 验证截图等
├── src/
│   └── ChineseChess.Core/               # 已实现：规则 + Engine/
│       └── Engine/{Evaluation,AiLevel,Search}.cs
├── tests/
│   └── ChineseChess.Core.Tests/         # MSTest，41 个测试通过
└── .gitignore
```

按开发计划，**M1 将扩展为 4 个项目**：`ChineseChess.Core`（+ 领域类型，零包）、独立的 `ChineseChess.Storage`（Core + Microsoft.Data.Sqlite）、`ChineseChess.App`（Avalonia + Arc，引用 Core + Storage）、`ChineseChess.Core.Tests`。

## 如何启动 App

**当前还没有 App 项目，无法启动窗口。** M1 WP-1 创建 `src/ChineseChess.App/` 后，用：

```bash
dotnet run --project src/ChineseChess.App -c Release
```

配置要点：`.UsePlatformDetect().UseArc(arc => arc.UseArcControls())`；不写 `WithTheme/ArcAppearance/StyleInclude`；XAML 用 `xmlns:arc="https://github.com/AIDotNet/TKCode.Arc"`；字体栈 `Microsoft YaHei UI, Microsoft YaHei, SimHei, Segoe UI`。

## 文档索引

| 文档 | 用途 |
|---|---|
| `docs/产品方案-离线人机象棋客户端.md` | 功能、规则、数据设计（§7.3 DDL）、架构（§8）、验收（§9）、§11 已关闭问题、附录 A/B/C |
| `docs/UI规格说明.md` | 7 屏线框/文案/状态表、附录 B Arc 1.3.2 控件实证与退路 |
| `docs/Core接口契约.md` | Core 公开类型签名；§8 类型待 M1 接线定稿 |
| `docs/测试用例矩阵.md` | 规则引擎用例编号（R/N/C/B/A/K/P/L/E）、perft 基准、验证结果 |
| `docs/技术验证报告.md` | Step 0 四项冒烟结论与剩余风险 |
| 开发计划（见上方路径） | Phase 0 + M1 任务级工作包 + M2/M3 模块级 + M4/M5 路线图 |

**口径纪律**：AI 参数**以代码为准**（`Engine/AiLevel.cs`）：L1 小师弟 2/400ms/Noise150/失误率60%/0–300，L2 同班同学 3/800ms/90/35%/0–220，L3 大师兄 5/1600ms/40/15%/0–160，L4 小棋王 6/2500ms/0/0%；失误采样见 `Search.ChooseWithHumanError`。评估分单位统一叫**厘兵**。L3 单步验收 ≤1.6 s（低端 ≤2.5 s）。
