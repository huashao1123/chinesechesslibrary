# 象棋小馆 · 少儿中国象棋离线人机对战客户端

Windows 桌面、**纯离线**的儿童中国象棋人机对弈客户端（应用名「象棋小馆」）。
技术栈：.NET 10 + Avalonia 12.2.1 + TKCode.Arc 1.3.2 + SQLite。

> 英文版：[README.en.md](README.en.md)
> 唯一有效产品方案：`docs/产品方案-离线人机象棋客户端.md`（`docs/archive/` 是作废旧稿，不要当依据）

## 1. 当前状态

**M1–M3 主体已落地**，4 个项目全部可编译、测试全绿。核心闭环（对局 → 复盘 → 强制休息）已打通。

| 模块 | 状态 |
|---|---|
| 规则引擎（走法生成、终局判定、FEN、Zobrist、重复检测） | ✅ 完成，perft 1–4 精确匹配（初始局面 + Position 2），depth5 仅测吞吐 |
| AI 引擎（四档难度、alpha-beta、人类失误注入、杀棋求解） | ✅ 完成 |
| 对局流程（点击解析、悔棋归因、断点续局、每手落库） | ✅ 完成 |
| 查看对方走法（点对方棋子显示它能走到哪，不落子） | ✅ 完成（第三期） |
| 协议和棋（局面均衡才可和，和棋算一局） | ✅ 完成（第三期） |
| SQLite 持久化（迁移 v1→v5、自动备份、数据导出） | ✅ 完成 |
| Avalonia UI（S1–S7 七屏 + 托盘 + 主题切换） | ✅ 完成 |
| 复盘分析（关键点挑选、建议着法、分类文案） | ✅ 完成 |
| 杀法闯关（40 关 6 分类、含 2 步杀、星级结算、提示分级） | ✅ 完成（第二期） |
| 中文语音播报（吃子 / 将军 / 胜 / 负） | ✅ 完成 |
| 音效中的普通走子提示音 | ✅ 完成（系统蜂鸣） |
| 推演模式（按住拖动试走 3 步，不落子不落库） | ✅ 完成（第二期） |
| 成长总结（趋势 + 能力 6 维度） | ✅ 完成（第二期） |
| 置换表、让子让先 | ⬜ 路线图（M4/M5） |

## 2. 环境要求

- **.NET SDK**：需能编译 `net10.0`。仓库**没有 `global.json`**，不锁 SDK 版本（本机装有 5/6/9/10/11，任一可用）。
- 依赖包（Avalonia 12.2.1 系列、TKCode.Arc 1.3.2、Microsoft.Data.Sqlite 10.0.15、CommunityToolkit.Mvvm 8.4.2、MSTest 4.2.3）已在本机 NuGet 缓存。
- 仅支持 Windows 桌面（发声用 `winmm`/`kernel32` P/Invoke，单实例用全局命名 Mutex）。
- ⚠️ `C:\Users\longhaihua\Directory.Build.props` 会把 `C:` 下的工程 TFM 强制为 net6.0。本仓库在 `D:` 不受影响；在 `C:` 临时目录建探针工程时需放一个空 `Directory.Build.props` 截断继承。

## 3. 构建、测试与运行

**所有构建、测试、性能判断一律用 `-c Release`。** Debug 下同套测试慢约 10 倍（perft(5) 从 12 s 变 115 s）。

```powershell
# 构建全解决方案（约 27 s）
dotnet build ChineseChess.slnx -c Release

# 运行测试（测试全绿，约 18 s）
dotnet test ChineseChess.slnx -c Release

# 启动客户端（单实例；第二实例会唤回已有窗口）
dotnet run --project src/ChineseChess.App -c Release

# 校验题库（每关：合法开局 / 唯一首手 / 解存在 / 最短步数 / 解数）
dotnet run --project tools/PuzzleVerifier/PuzzleVerifier.csproj -c Release

# 重新生成题库
dotnet run --project tools/PuzzleVerifier/PuzzleVerifier.csproj -c Release -- --generate puzzles/builtin.json
```

`tools/PuzzleVerifier` **不在 `ChineseChess.slnx` 里**，必须单独 `dotnet run`。

### 发布打包

```powershell
# 生成 portable zip + MSI 安装包，产物在 dist/
powershell -ExecutionPolicy Bypass -File tools/package.ps1 -Version 1.2.0
```

产物：
- `dist/ChineseChess-1.2.0-portable-win-x64.zip`：解压即用，自包含单文件 exe（约 46 MB）。
- `dist/ChineseChess-1.2.0-win-x64.msi`：per-user 安装（无需管理员），开始菜单 + 可选桌面快捷方式。

打 `v*` 标签并推送时，`.github/workflows/release.yml` 会自动构建两个产物并挂到 GitHub Release。

## 4. 目录结构

```
chinesechess/
├── ChineseChess.slnx            # 4 个项目（.slnx 新格式，不是 .sln）
├── AGENTS.md                    # 协作约定与已知坑
├── README.md / README.en.md
├── content/
│   ├── strings.json             # 界面文案（可热替换）
│   └── templates.json           # 复盘文案模板（可热替换）
├── puzzles/builtin.json         # 内置题库 40 关 6 分类（随包只读）
├── docs/                        # 产品方案 / UI 规格 / Core 契约 / 测试矩阵 / 技术验证报告
│   ├── archive/                 # 作废旧稿
│   └── assets/arc-verify/       # Arc 控件验证截图
├── src/
│   ├── ChineseChess.Core/       # 规则 + AI + 领域类型，零 NuGet 包引用
│   │   ├── Engine/              # Evaluation / AiLevel / Search / MateSolver
│   │   └── Analysis/            # ReviewAnalyzer
│   ├── ChineseChess.Storage/    # SQLite 持久化，依赖 Core
│   └── ChineseChess.App/        # Avalonia UI，依赖 Core + Storage
│       ├── Views/  ViewModels/  Services/
│       └── Assets/              # 托盘图标 + 4 个中文语音 wav
├── tests/ChineseChess.Core.Tests/  # MSTest，同时引用 Core / Storage / App
└── tools/PuzzleVerifier/        # 题库生成与校验 CLI
```

依赖方向必须是 `App → Storage → Core`。**Core 不允许加任何包引用。**

## 5. 数据位置

- 数据库：`%LocalAppData%\ChineseChess\chess.db`（WAL、`foreign_keys=ON`、`busy_timeout=3000`）
- 自动备份：`%LocalAppData%\ChineseChess\backups\chess-YYYYMMDD-HHmm.db`，保留最近 3 份
- 可热替换内容：`%LocalAppData%\ChineseChess\content\{strings,templates}.json` —— 仅本地缺失时写入，之后以本地副本为准，**可直接改文件换文案**
- 题库：`%LocalAppData%\ChineseChess\puzzles\builtin.json` —— 每次启动与包内版本逐字节比对，不一致就覆盖，**本地改动不会保留**
- 托盘诊断日志：`%LocalAppData%\ChineseChess\tray-diagnostics.log`
- 设置页「导出数据」→ 桌面 `chess-backup-YYYYMMDD-HHmm.db`

数据库不可用时应用会降级到临时库并置 `DbAvailable=false`，**禁止开新局**（防止绕过硬锁）。

## 6. 产品口径（以代码为准）

- **AI 四档**只认 `src/ChineseChess.Core/Engine/AiLevel.cs`：

| 档位 | 深度 | 噪声 | 失误率 | 失误上限 | 时限 |
|---|---|---|---|---|---|
| 小师弟 | 2 | 150 | 60% | 300 | 400 ms |
| 同班同学 | 3 | 90 | 35% | 220 | 800 ms |
| 大师兄 | 5 | 40 | 15% | 160 | 1600 ms |
| 小棋王 | 6 | 0 | 0% | 0 | 2500 ms |

  `MinBlunderLoss` 必须为 0，否则失误注入失效（损失超上限时候选为空，退化成永远走最优）。评估分单位叫**厘兵**。
- **棋盘**：`sbyte[90]`，`index = row*9 + col`；**row 0 是黑方底线，row 9 是红方底线**；符号即颜色（正红负黑），绝对值即棋种。走子用 `MakeMove/UnmakeMove` 原地回退，**不克隆棋盘**。
- **终局判定优先级**：无合法走法（将死 / 困毙，都判负）→ 子力不足 → 120 ply 无吃子 → 三次重复（长将优先判负）。
- **悔棋**：每局固定 3 次，必选原因（看漏 / 算错 / 点错），终局后无效。
- **求和**：双方静态评估差 ≤ 300 厘兵（约一匹马）才同意和棋，否则对局继续、只在面板提示。和棋算一局。
- **点对方棋子**：只显示它能走到哪里（紫色虚线），不落子。已选中己方子时点可吃的对方子仍然是吃子。
- **难度自适应**：仅统计完整对局且未跳过复盘；连赢 3 盘且平均失误 < 2 → 升一档并告知；连输 2 盘 → 降一档不告知；手动选择永远优先。
- **强制休息**：首局免休息；此后一次连续使用内累计满 10 局 **或** 累计对局时长满 45 分钟 → 休息 10 分钟，休息页硬锁不可跳过。设置页可改休息时长（5/10/15 分钟，长按 3 秒 + 二次确认）。
- **关闭主窗口**：每次询问 / 直接退出 / 最小化到托盘，可记住选择。
- **主题**：浅色 / 深色 / 跟随系统，基于 Arc 主题机制，不自建资源字典。
- **闯关**：40 关 6 分类（一步杀 8 / 双车错·重炮·天地炮 6 / 马后炮·卧槽马 8 / 铁门栓·白脸将·对面笑 6 / 大胆穿心·二鬼拍门 6 / 车马冷着·海底捞月 6），含 2 步杀，difficulty 1–4 全覆盖。星级：用过提示或错 ≥2 次 → 1 星；错 1 次 → 2 星；否则 3 星。
- **推演**：对局中按住棋子拖动试走，松手不落子；3 步上限，可撤销重试；退出恢复真实局面，全程不触发 AI、不落库。
- **成长总结**：我的棋谱累计 ≥10 局显示趋势（胜负/失误/时长）与能力（最常犯的错/悔棋原因/复盘修正率）。

## 7. 已知坑（详见 `AGENTS.md`）

- Arc 1.3.2 只能用 `arc:SegmentedOption`，`<arc:SegmentedItem>` 编译通过但启动抛 `MethodAccessException`
- `arc:Countdown` 单位标签硬编码英文 → 休息倒计时改自绘 `TextBlock`
- 官方 README 是 1.3.3 的，`ArcAppearance` / `ArcAccentPreset` / `WithTheme` 在 1.3.2 不存在
- 正确注册：`.UsePlatformDetect().UseArc(arc => arc.UseArcControls())`，`App.axaml` 保留 `<FluentTheme/>`
- XAML 必须显式设中文字体栈 `Microsoft YaHei UI, Microsoft YaHei, SimHei, Segoe UI`
- 颜色/间距用 Arc 设计令牌，不写十六进制；文案不用感叹号
- `.gitignore` 里的 `publish/**/*.app` 是为修历史 bug 而写——裸写 `*.app` 会把 `src/ChineseChess.App` 源码目录一起忽略掉

## 8. 文档索引

| 文档 | 用途 |
|---|---|
| `docs/产品方案-离线人机象棋客户端.md` | 功能、规则、数据设计、架构、验收 |
| `docs/UI规格说明.md` | S1–S7 线框/文案/状态表、附录 B Arc 控件实证与坑 |
| `docs/Core接口契约.md` | Core 公开类型签名与语义 |
| `docs/测试用例矩阵.md` | 规则用例编号（R/N/C/B/A/K/P/L/E）、perft 基准、验证结果 |
| `docs/技术验证报告.md` | Step 0 冒烟结论与剩余风险 |
| `AGENTS.md` | 协作约定、构建纪律、已知坑 |

**口径纪律**：代码与文档冲突时**以代码为准**，并同步修正文档。
