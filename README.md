<div align="center">

<br/>

<img src="front/public/dex.png" height="80" width="80" alt="DeEarthX Logo"/>

# DeEarthX V4

**一键将 Minecraft 整合包转换为可运行的服务端**

[English](README.en.md) | 简体中文

<br/>

[![Github release](https://img.shields.io/github/v/tag/xcclycx/DeEarthX-CE?style=for-the-badge&logo=github&label=Release)](https://github.com/xcclycx/DeEarthX-CE/releases)
[![GitHub](https://img.shields.io/github/license/xcclycx/DeEarthX-CE?style=for-the-badge&color=blue)](https://github.com/xcclycx/DeEarthX-CE/blob/main/LICENSE)
[![GitHub last commit](https://img.shields.io/github/last-commit/xcclycx/DeEarthX-CE?style=for-the-badge&color=orange&label=Last%20Commit)](https://github.com/xcclycx/DeEarthX-CE/commits/main)
[![GitHub issues](https://img.shields.io/github/issues/xcclycx/DeEarthX-CE?style=for-the-badge&color=red)](https://github.com/xcclycx/DeEarthX-CE/issues)
[![GitHub pull requests](https://img.shields.io/github/issues-pr/xcclycx/DeEarthX-CE?style=for-the-badge&color=green)](https://github.com/xcclycx/DeEarthX-CE/pulls)

<br/>

<a href="https://qm.qq.com/q/REPt0kcuYu">
  <img src="front/public/QQ.png" height="16" width="16" alt="QQ"/>
  加入Q群
</a>
&nbsp;&nbsp;·&nbsp;&nbsp;
<a href="https://www.bilibili.com/video/BV1xXwRzpEMh">
  <img src="front/public/bilibili.svg" height="16" width="16" alt="Bilibili"/>
  宣传片
</a>

<br/><br/>

</div>

---

> [!WARNING]
> 模组可能过滤不干净，且制作的服务端**禁止用于售卖**！

---

## 项目概述

DeEarthX V4 是一个 **Windows 桌面应用**，帮你快速把客户端整合包转换成可运行的服务端。拖入整合包文件，选择模式，即可获得开箱即用的服务端——无需手动配置。

---

## 核心功能

<table>
<tr>
<td width="50%">

### 整合包支持

| 格式 | 状态 |
|------|------|
| CurseForge | ✅ |
| Modrinth | ✅ |
| MCBBS | ✅ |
| MultiMC Pack | ❌ |

</td>
<td width="50%">

### 模组加载器

| 加载器 | 状态 |
|--------|------|
| Forge | ✅ |
| NeoForge | ✅ |
| Fabric | ✅ |
| Quilt | ❌ |

</td>
</tr>
</table>

### 智能模组过滤

自动区分**客户端**和**服务端**模组，采用多策略多服少系统：

| 优先级 | 策略 | 说明 |
|--------|------|------|
| 平 | **Dexpub**（Galaxy Square） | 社区维护数据库，同时判定客户端与服务端模组 |
| 平 | **Hash + Modrinth** | 并行哈希匹配与 Modrinth API 查询 |
| 平 | **Mcmod** | 查询 mcmod.cn 获取模组分类 |
| 平 | **Mixin** | 对未判定模组进行 Mixin 配置分析 |

> 高优先级策略的判定结果**不可被低优先级策略覆盖**。

### 工作模式

| 模式 | 说明 |
|------|------|
| **开服模式** | 完整流程——下载服务端 jar、模组加载器，并过滤模组 |
| **上传模式** | 仅模组过滤——不下载服务端文件 |

### 镜像加速

内置国内下载镜像：

- **BMCLAPI** — 可配置（`on` / `off`）
- **MCIMirror** — 可配置（`on` / `off` / `partial`）

### 多语言

| 语言 | 代码 |
|------|------|
| 简体中文 | `zh-CN` |
| 繁體中文 (香港) | `zh-HK` |
| 繁體中文 (台灣) | `zh-TW` |
| English | `en-US` |

---

## 工作流程

![1.png](docs/1.png)

---

## 技术架构

<table>
<tr>
<th>后端</th>
<th>前端</th>
<th>打包</th>
</tr>
<tr>
<td>

- C# (.NET 10)
- ASP.NET Core
- Socket.IO (自实现协议)
- Tomlyn (TOML 解析)
- 单文件发布 → `core.exe`

</td>
<td>

- Vue 3 (Composition API)
- TypeScript
- Tauri 2 (Rust)
- Ant Design Vue
- Tailwind CSS
- Vue I18n

</td>
<td>

- dotnet publish (后端发布)
- Tauri CLI (前端构建)
- Inno Setup 6 (安装包)
- UPX (EXE 压缩)

</td>
</tr>
</table>

---

## 项目结构

```
DeEarthX-CE/
├── backend-net/              # .NET 后端
│   ├── src/
│   │   ├── DeEarthX.Web/     # ASP.NET Core 入口 (端口 37019；含 Ai/ 与 Dsh/ 模块)
│   │   ├── DeEarthX.Core/    # 核心抽象与配置
│   │   ├── DeEarthX.Dearth/  # 模组过滤引擎
│   │   ├── DeEarthX.Dex/     # Dex 服务
│   │   ├── DeEarthX.Galaxy/  # Galaxy 服务
│   │   ├── DeEarthX.Infrastructure/ # 基础设施 (下载/加密/Java/ZIP)
│   │   ├── DeEarthX.ModLoader/      # 模组加载器 (Forge/Fabric/NeoForge)
│   │   ├── DeEarthX.Platform/       # 平台适配 (CurseForge/Modrinth)
│   │   ├── DeEarthX.Plugins/        # 插件系统
│   │   ├── DeEarthX.Realtime/       # 实时通信 (Socket.IO)
│   │   └── DeEarthX.Templates/      # 模板管理
│   └── publish/              # 构建产物
├── front/                    # Tauri + Vue 前端
│   ├── src/                  # Vue 源码
│   ├── src-tauri/            # Rust/Tauri 源码
│   │   ├── installer/        # Inno Setup 脚本
│   │   └── binaries/         # 后端 EXE/DLL (构建时复制)
│   └── scripts/              # 构建脚本
├── galaxy/                   # Galaxy 社区服务端 + Web 前端
├── scripts/                  # 构建 / DSH 内嵌 / 产物同步脚本
├── IS6/                      # Inno Setup 6 编译器
├── .build/                   # 构建工具 (UPX 等)
├── b2f.js                    # 构建辅助脚本
└── package.json              # 根构建配置
```

---

## 安装说明

1. 从 [Releases](https://github.com/xcclycx/DeEarthX-CE/releases) 下载最新安装包
2. 运行安装程序
3. 启动 DeEarthX——即可使用

> **提示：** 建议不要安装在 C 盘，避免权限问题。

---

## AI 模式（内嵌 DSH / DeepSeek Harness）

AI 模式已改为**内嵌 DeepSeek Harness**：安装包自带 DSH 运行时与独立 Node，无需用户预装任何环境。

### 使用流程

1. 侧边栏打开「AI 模式」；
2. **必须先点「启动」** —— 未启动时页面只展示历史记录，不能对话；
3. 启动后 DSH 以本地服务方式嵌入页面（带 token 的本机地址），对话、工具、插件全部由 DSH 处理；
4. 停止后仍可在同一页面查看历史会话（直接读取 DSH 数据目录，不依赖进程）。

### 内嵌内容（安装包体积约 +580MB）

| 资源 | 说明 |
|---|---|
`resources/dsh/` | DSH 运行时（`@deepseek-ai/dsh` 及其依赖） |
`resources/node/node` | 官方 Node 独立分发，用户机器不需要装 Node |

运行时探测顺序：环境变量 `DEEARTHX_DSH_RUNTIME` → 程序目录 `dsh/` → `resources/dsh/` → 本机 npx 缓存（开发回退）。

内嵌步骤由 `scripts/embed-dsh.mjs` 完成，构建时自动执行；`DEEARTHX_SKIP_DSH=1` 可跳过（生成不含 AI 运行时的轻量包）。

### 安装包的两个变体（含 / 不含运行时）

| 变体 | 命令 | 产物 | 是否内置 Node.js | 适用场景 |
|---|---|---|---|---|
**包含运行时** | `pnpm run build:with-runtime`（= `pnpm run build`） | `DeEarthX-V4_<ver>_amd64.deb` | ✅ 是（约 195 MB） | 用户机器没有 Node，开箱即用 |
**不含运行时** | `pnpm run build:no-runtime` | `DeEarthX-V4_<ver>_amd64-no-runtime.deb` | ❌ 否（约 150 MB） | 用户已自备 Node，节省体积 |

两个变体**都内置 DSH 本体**，差别只在有没有 `resources/node/node`：

- 含运行时：运行时探测直接命中 `resources/node/node`，无需任何外部依赖；
- 不含运行时：探测跳过内置 Node，回退到系统 PATH 中的 `node`；未安装 Node 时「启动」会明确提示
  「未找到 Node 运行时」，可在 AI 模式 → 设置里手动指定 node 路径。

> `DEEARTHX_SKIP_DSH=1 pnpm run build` 可完全跳过 DSH 内嵌（生成不含 AI 运行时的最简包）。

---

### DSH 本体改造（不再用插件/补丁插点）

DSH 不是在运行时用 `--patch` 或插件「插」进去改的，而是**构建期直接修改 DSH 自带的 bundle 配置**
（`scripts/patch-dsh.mjs`，随 `embed-dsh.mjs` 自动执行）：

| 修改点 | 文件 | 内容 |
|---|---|---|
删除内置默认模型 | `dsh-base/cordis.patch.yml` | 禁用 `llm-deepseek`、`llm-deepseek-account` |
默认模型直连本软件 | 同上 | `agent-default-model` → `provider: deearthx` / `model: kilo-auto/free` |
接入本软件免费模型 | 同上 | `llm-pi-ai.providers.deearthx`：`openai-completions` → `http://127.0.0.1:37020/ai/v1` |
关闭 API Key 引导 | `dsh-web-app/cordis.patch.yml` | `ui-settings-models.credentialOnboarding: false` |
默认启用语音输入 | 同上 | `speech-to-text`、`speech-to-text-sensevoice`、`api-speech-to-text`、`ui-voice-input` |

**没有插件、没有 overlay**：所有修改都写在内嵌 DSH 自己的配置文件里，重复执行幂等（只替换 `deearthx` 标记块）。

### AI 模式提示词、工作区与备份

- **提示词**：构建期把本软件 AI 模式的提示词（`prompts/ai-mode.md`）**直接写入 DSH 四个预设的
  `persona.prefix`**，替换 DSH 默认的「You are a coding agent…」，DSH 每次打开都用这套提示词，
  其中包含 `{{cwd}}`（当前工作区）与 `{{model}}`。
- **工作区定位**：启动 DSH 时进程工作目录 = 用户要操作的目录
  （优先 `instance/<整合包名>`，也可在 AI 模式页「工作区」按钮指定），因此 DSH 的文件工具直接落在该目录。
- **自动备份**：每次点「启动」都会在工作区上生成一份 `auto` 备份；失败不阻断启动。
- **手动备份 + 备份历史**：AI 模式页「立即备份」「备份历史」按钮；
  每条记录标注 **自动 / 手动 / 恢复**，并列出相对上一份的新增、修改、删除、恢复文件，可一键「恢复」。
  备份存放在 `<应用数据目录>/backups/<id>/`（`manifest.json` + `files/`），保留最近 30 条。

接口：

```bash
GET  /dsh/workspace              # 当前工作区 + 候选目录
PUT  /dsh/workspace  {dir}       # 切换工作区
GET  /dsh/backups                # 备份历史（含差异）
POST /dsh/backups                # 手动备份
POST /dsh/backups/{id}/restore   # 恢复并生成一条 restore 记录
```

### 模型桥接（DSH 直接用本软件的免费模型）

- 后端固定监听 `127.0.0.1:37020`（与主端口无关，用户改主端口也不影响），提供 OpenAI 兼容端点：
  - `GET  /ai/v1/models`
  - `POST /ai/v1/chat/completions`（支持 `stream`；上游免费池不支持流式时由本端点合成标准 SSE，并透传 `tool_calls`）
- 模型来源就是本软件「AI 模式」的配置：默认 Kilo 免密免费池；用户改成自定义 API 后 DSH 自动沿用
- 免费池模型偶发 503 时自动降级（`kilo-auto/free` → `cohere/north-mini-code:free` → `liquid/lfm-2.5-2.6b:free` → …）

### 自动配置（无需填 API Key）

DSH 默认会在没有任何可用模型凭据时弹出「添加一个 API Key 开始使用」。本产品在启动 DSH 时
会自动注入一份补丁（`<DSH数据目录>/deearthx-auto.patch.yml`，参数 `--patch`），把
`ui-settings-models.credentialOnboarding` 置为 `false`，因此**该引导不会出现** —— 免费模型由程序侧统一配置。

如需手动查看/调整，该文件每次启动会被覆盖，请不要手工编辑。

### 工作区自动配置

启动 DSH 时自动注入的补丁（`<DSH数据目录>/deearthx-auto.patch.yml`）除关闭 API Key 引导外，还会：

1. **默认启用内置语音输入插件**（与 DSH 自带 bundle 完全一致的四条插件）：
   - `speech-to-text`（默认 provider = `sensevoice-local`）
   - `speech-to-text-sensevoice`（本地 SenseVoice 识别）
   - `api-speech-to-text`、`ui-voice-input`（界面语音按钮）
2. **语音模型目录**：`<DSH数据目录>/speech-to-text/sensevoice`，
   SenseVoice 模型会在**首次使用语音输入时自动从 HuggingFace / hf-mirror 下载**（无需手动安装）。
3. **主题自动跟随本软件**：切换软件明暗主题后，程序把
   `ui-theme.preference`（light / dark）写入 DSH 的 `profiles/web/settings.yaml`，
   DSH 监听该文档并热切换。

### 插件 DSH 识别

插件安装/列表时扫描插件目录，命中任意一条即标记为「DSH 插件」：

- 存在 `dsh-plugin.json`、`cordis.yml`、`cordis.patch.yml`；
- `package.json` 依赖含 `@deepseek-ai/` 或 `dsh-` 前缀包；
- 源码/配置中出现 `@deepseek-ai/` 引入、`deepseek-harness`、`DSH_HOME` 等标记。

识别结果在 AI 模式页展示，并据此选择以 DSH 为工作模板。

### 数据目录与迁移

DSH 数据默认在应用数据目录的 `dsh-home/`（会话、配置、插件）。设置里可「迁移到指定目录」：
先完整复制到目标目录，成功后才切换配置，原目录保留，确认后可手动删除。

### 人工审核开关

默认**开启**：AI 的修改/下载/新增文件都必须由你逐条通过才生效。
可在 AI 模式 → 设置里关闭，但会弹出安全警告确认；关闭后变更立即执行，存在误改风险。

---


服务端/整合包出错时，AI 模式会读取最近的错误与日志、检查模组是否兼容，并给出修复或补装模组的方案。
**所有改动都必须经过你手动审核后才会生效。**

### 默认免 Key 模型

开箱即用：默认走 Kilo AI 公共网关的免费模型池（`kilo-auto/free` 等 17 个免费模型），
不需要账号、不需要 API Key。模型清单实时向上游拉取，可在「AI 模式 → 模型」里选择。

> 也可切换为自定义 OpenAI 兼容 API（填 Base URL / API Key / 模型 id），Key 只保存在本机
> `ai-config.json`，接口只回显 `hasApiKey` 与末四位。
>
> 模板里的 OpenCode Zen 免密车道已按 v2 客户端指纹接入，但上游自 2026-10-24 起对非官方
> 客户端统一返回 `403 FreeTierError`，因此默认车道是 Kilo；该车道保留，上游放开后即可直接选用。

### 审核闸门（核心安全设计）

AI 不能直接改文件或下载。它只能生成「待审核提案」，写入 `ai-proposals.json`：

| 提案类型 | 通过后的行为 | 拒绝后的行为 |
|---|---|---|
| `file_write` | 备份原文件为 `*.ai-<时间>.bak` 后写入 | 仅改状态，不触碰磁盘 |
| `mod_download` | 下载到整合包 `mods/` 目录 | 仅改状态，不下载任何内容 |

路径白名单：AI 只能修改应用数据目录内的文件，越界提案会被拒绝执行。

### AI 可调用的查询 API

AI 在分析过程中会调用这些接口（也可手动访问核对结论）：

```bash
# 查询模组是否存在、本地有哪些版本号、Galaxy 注册表是否收录
GET /ai-tools/mod/{modId}[?dir=mods目录]

# 模型清单 / 对话 / 待审核提案
GET  /ai/models
POST /ai/chat          { "message": "...", "errorContext": "报错文本" }
GET  /ai/proposals
POST /ai/proposals/{id}/approve
POST /ai/proposals/{id}/reject
GET  /ai/suggest       # 报错后是否应提示「可使用 AI 模式」
```

### 报错即提示

启用 AI 模式后，后端一产生程序错误，前端会在 8 秒内弹出提示：
「检测到服务端报错，可使用 AI 模式自动检查并优化」，点击即可带着错误上下文进入 AI 分析页。

---

## 系统要求

| 要求 | 开服模式 | 上传模式 |
|------|:--------:|:--------:|
| Windows / Linux / macOS | ✅ | ✅ |
| .NET 运行时（仅「运行时版本」需要） | ✅ | ✅ |
| Java 运行环境 | ✅ | ❌ |

> **Linux 说明**：桌面版通过 `.deb` 安装（`bash` 会自动检测 Java：扫描 `JAVA_HOME`、`/usr/lib/jvm`、`~/.sdkman` 等，并用 `which` 查找 PATH）。
> 「独立版本」自带 .NET 运行时，无需预装；「运行时版本」需自行安装 .NET 10 运行时。

**支持 Minecraft 版本：** 1.16.5 → 最新版

---

## 开发

### 环境要求

| 工具 | 版本 |
|------|------|
| .NET SDK | 10.0+ |
| Node.js | 24+ |
| pnpm | 9+ |
| Rust | stable |
| Inno Setup 6 | 内置于 `IS6/` |

### 开发命令

```bash
# 安装前端依赖
pnpm install

# 前端开发服务器（端口 9888）
cd front && pnpm run dev

# Tauri 开发模式（Vite + Tauri 窗口）
cd front && pnpm run tauri-dev

# 后端开发模式（端口 37019）
cd backend-net && dotnet run --project src/DeEarthX.Web
```

### 生产构建

```bash
# 跨平台增量构建（并行产生 4 个后端发行版，产出到 dist/）
#   linux-runtime / linux-standalone / windows-runtime / windows-standalone
node scripts/build.mjs

# 指定目标 / 强制重建 / 附带 Tauri Linux 桌面包
node scripts/build.mjs linux-standalone windows-runtime
node scripts/build.mjs --force
node scripts/build.mjs --with-tauri

# 或经由 pnpm 脚本
pnpm run build:dist
pnpm run build:dist:force
```

> **增量打包**：脚本按后端源码与产物内容哈希缓存，仅重新构建有变更的目标。
> 缓存文件为根目录 `.build-cache.json`。四个目标的 `dotnet publish` 并行执行。

构建产物：

| 目标 | 说明 | 产物 |
|------|------|------|
| `windows-runtime` | Windows · framework-dependent | `dist/DeEarthX-Core-windows-win-x64-runtime.zip` |
| `windows-standalone` | Windows · 自包含单文件（含 UPX） | `dist/DeEarthX-Core-windows-win-x64-standalone.zip` |
| `linux-runtime` | Linux · framework-dependent | `dist/DeEarthX-Core-linux-linux-x64-runtime.tar.gz` |
| `linux-standalone` | Linux · 自包含单文件 | `dist/DeEarthX-Core-linux-linux-x64-standalone.tar.gz` |

每个产物附带 `.sha256` 校验文件，`dist/manifest.json` 汇总全部产物哈希。

> 桌面应用打包（Tauri 自带 bundle）使用：
>
> ```bash
> pnpm run build
> ```
>
> - **Windows**：Tauri `.exe` → Inno Setup 安装包 → 移动到根目录并 zip。
> - **Linux**：Tauri 自带 bundle，产出 `front/src-tauri/target/release/bundle/deb/*.deb`；
>   同时尝试打 `appimage`（需联网下载 linuxdeploy，网络不可用时自动跳过、仅告警）。
> - **UPX**：Windows 用 `.build/upx.exe`、Linux 用 `.build/upx`；缺失或架构不匹配时自动跳过（仅体积优化，不影响功能）。

桌面构建流程（`scripts/build-desktop.mjs`，跨平台）：

1. `backend` — dotnet publish 编译 .NET 后端
2. `rename-backend` — DeEarthX.Web[.exe] → core[.exe]
3. `upx` — UPX 压缩（可选，容错）
4. `back2front` — 复制后端文件到 Tauri binaries/（externalBin 侧车）
5. `tauri` — Tauri 自带 bundle
6. `back2target` — 复制后端文件到 target/release/
7. [Windows] `inno` — Inno Setup 安装包
8. [Windows] `build2root` — 移动安装包到根目录并 zip

> **Linux 编译依赖**：Tauri 需要系统库，Ubuntu/Debian 下：
>
> ```bash
> sudo apt-get install -y pkg-config libwebkit2gtk-4.1-dev libgtk-3-dev libsoup-3.0-dev
> ```

---

## 开发团队

<table>
<tr>
<td align="center" width="50%">
  <img src="front/public/tianpao.jpg" width="80" height="80" style="border-radius:50%" alt="Tianpao"/><br/>
  <b>Tianpao</b><br/>
  <sub>核心开发</sub>
</td>
<td align="center" width="50%">
  <img src="front/public/xcc.jpg" width="80" height="80" style="border-radius:50%" alt="社区版本开发者"/><br/>
  <b>社区版本开发者</b><br/>
  <sub>CE核心开发\功能优化</sub>
</td>
</tr>
</table>

---

## ⭐ Star History

<a href="https://www.star-history.com/?repos=xcclycx%2FDeEarthX-CE&type=date&legend=top-left">
 <picture>
   <source media="(prefers-color-scheme: dark)" srcset="https://api.star-history.com/image?repos=xcclycx/DeEarthX-CE&type=date&theme=dark&legend=top-left" />
   <source media="(prefers-color-scheme: light)" srcset="https://api.star-history.com/image?repos=xcclycx/DeEarthX-CE&type=date&legend=top-left" />
   <img alt="Star History Chart" src="https://api.star-history.com/image?repos=xcclycx/DeEarthX-CE&type=date&legend=top-left" width="100%" />
 </picture>
</a>

---

<div align="center">

**DeEarthX-CE** — [xcclycx](https://github.com/xcclycx) X [Tiaopao](https://github.com/Tianpao) 出品

</div>

# Hello~

# Linux怎么重新安装？

```bash
# 1. 卸载旧版
sudo dpkg -r de-earth-x-v4

# 2. 彻底停掉残留的旧后端（关键！）
fuser -k 37019/tcp
# 确认已释放（应无输出）
ss -tln | grep 37019

# 3. 安装 beta3
sudo dpkg -i ~/DeEarthX-CE/DeEarthX-V4_4.1.0-beta1_amd64.deb

# 4. 启动（从应用菜单或命令）
dex-v4-ui
```