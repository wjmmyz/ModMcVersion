# ModMcVersion

扫描 Minecraft `mods` 文件夹，自动查询**每个 mod 所支持的最新 Minecraft Fabric版本**。

数据来自 [Modrinth](https://modrinth.com) 与 [CurseForge](https://www.curseforge.com)，两个源交叉验证，取报告版本更新的那个。全部使用免密钥接口，不需要注册任何账号。

## 截图 / 输出示例

| Mod 文件 | 项目 | 数据源 | 支持的最新 MC | 最新正式版 MC |
|---|---|---|---|---|
| sodium-fabric-0.9.2+mc26.2.jar | sodium | Modrinth | 26.3 | 26.3 |
| EnchantmentDescriptions-fabric-MC26.2-26.2.0.2.jar | enchantment-descriptions | CurseForge | 26.3 | 26.3 |
| libIPN-fabric-26.2-6.8.3.jar | libipn | Modrinth | 26.2 | 26.2 |

## 工作原理

1. **读取 jar**：解压每个 `.jar`，读取 `fabric.mod.json` / `quilt.mod.json`，拿到真实的 Mod ID、名称、版本（不靠猜文件名）。
2. **推断加载器**：从文件名和 Mod ID 判断 `fabric` / `forge` / `neoforge` / `quilt`。
3. **查询 Modrinth**：先用 Mod ID 直接查项目，再做一次相关性搜索，然后按名称相似度 + 加载器匹配 + 文件名版本号给候选打分，只对得分最高的几个拉取版本列表。
4. **查询 CurseForge**：通过免密钥镜像 `api.cfwidget.com` 交叉验证，凡是 Modrinth 没有或版本更旧的，以 CurseForge 为准。
5. **版本比较**：把 `1.21.4`、`26.2` 这类版本号按数字分段排序，忽略快照/预发布（无法排序的版本号），得出最新支持版本。

## 项目结构

```
mcmodcheck/
├── win/                     Win32 图形程序（WinForms）
│   ├── Program.cs           入口
│   ├── MainForm.cs          主窗口：文件夹选择、进度条、结果表格、导出
│   ├── Scanner.cs           读取 jar、解析 fabric.mod.json、猜 Mod ID
│   ├── Resolver.cs          核心：Modrinth + CurseForge 查询与合并
│   ├── Modrinth.cs          Modrinth v2 API 客户端（限速 + 重试）
│   ├── CurseForge.cs        CurseForge 免密钥客户端（cfwidget 镜像）
│   ├── Logic.cs             加载器推断、名称相似度、映射表
│   └── ModMcVersion.csproj
├── console/                 命令行版本（复用 win/ 下的源码）
│   ├── Cli.cs
│   └── ModMcVersion.Cli.csproj
└── tools/                   调试用 PowerShell 脚本
```

## 构建

需要 [.NET 8 SDK](https://dotnet.microsoft.com/download)。

```powershell
# 图形程序
cd win
dotnet build -c Release

# 打包成单文件 exe
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o ..\dist

# 命令行版本
cd ..\console
dotnet build -c Release
```

运行需要 **.NET 8 桌面运行时**（Windows Desktop Runtime）。

## 使用

### 图形界面

双击 `dist\ModMcVersion.exe`：

- 顶部填入 mods 文件夹路径，启动时自动扫描一次
- 表格按支持版本从新到旧排序，绿色=已解析，红棕色=未解析
- 可随时「停止」，可开关「使用缓存」（12 小时）
- 「导出 TSV」生成报告

缓存位置：`%LOCALAPPDATA%\ModMcVersion\cache.json`

### 命令行

```powershell
dotnet console\bin\Release\net8.0\ModMcVersionCli.dll <mods文件夹> [输出.tsv] [--no-cache]
```

跑完会打印请求统计：

```
Modrinth 请求 231 次，失败 0 次，最后错误：-
CurseForge 请求 33 次，失败 0 次，最后错误：-
```

## 修正识别错误的 mod

程序会尽量自动匹配，但有些 mod 的 ID 和平台 slug 完全对不上（改过名、被同名项目顶掉、只在 CurseForge 发布）。这时在 `win/Logic.cs` 里加一行映射：

```csharp
// Modrinth 映射
public static readonly Dictionary<string, string> KnownSlugs = ...
{
    { "enchdesc", "lullaby6-enchantment-descriptions" },
};

// CurseForge 映射（优先级更高，因为会跨源比较）
public static readonly Dictionary<string, string> KnownCfSlugs = ...
{
    { "enchdesc", "enchantment-descriptions" },
};
```

键是 Mod ID（也支持文件名猜出来的 ID），值是平台上的项目 slug。

## 已知限制

- **只读 `fabric.mod.json` / `quilt.mod.json`**：纯 Forge / NeoForge 的 jar（`META-INF/mods.toml`）读不到，只能靠文件名猜 ID，容易出错。
- **插件平台不覆盖**：Bukkit 插件主要发在 SpigotMC / Hangar / Polymart，Modrinth 和 CurseForge 都不收录，会显示「都找不到该项目」。
- **CurseForge 走的是第三方镜像** `api.cfwidget.com`：官方 API 需要 `x-api-key`，官网本身有 Cloudflare 校验。镜像挂了的话 CurseForge 那部分会静默跳过，不影响 Modrinth 结果。
- **预发布版本**：`alpha` / `beta` 也会被计入「支持的最新 MC」，同时单独给出「最新正式版 MC」列作对比。

## 许可

MIT
