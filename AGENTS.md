# AGENTS.md — DeEarthX-CE 工作区开发约定

> 本文件面向在本仓库工作的开发者与 AI 代理，记录**可从仓库中验证**的工程约定。
>
> - 事实基线：2026-10-24，`HEAD=fef87f39`（唯一提交 `first commit`），工作树包含大量未提交改动（见 §1.2）。
> - 仓库未定义的内容不臆造，统一标注「**待补充**」并汇总在 §8。
> - 文中以 `<...>` 表示需按实际情况替换的参数（如 `<版本>`），不是未完成内容。
> - 面向 AI 的具体编辑流程、校验清单与禁止事项见 [SKILL.md](SKILL.md)；本文件只写约定与事实。

---

## 1. 仓库构成与边界

### 1.1 子系统

| 子系统 | 路径 | 技术栈 | 入口 | 默认端口 / 产物 |
|---|---|---|---|---|
| 桌面应用后端 | `backend-net/` | C# / .NET 10 / ASP.NET Core Minimal API / Socket.IO 自实现 | `backend-net/src/DeEarthX.Web/Program.cs` | `37019`（AI 模型桥接固定 `37020`） |
| 桌面应用前端 | `front/` | Vue 3 + TypeScript + Vite 6 + Tauri 2（Rust）+ Ant Design Vue + Tailwind CSS 4 | `front/src/main.ts`、`front/src-tauri/src/lib.rs` | Vite 开发 `9888`；桌面包 `deb`（Linux） |
| Galaxy 社区服务端 | `galaxy/` | C# / .NET 10 / ASP.NET Core + EF Core | `galaxy/Program.cs` | `9800`（`GALAXY_PORT`） |
| Galaxy Web 前端 | `galaxy/web/` | Vue 3 + TypeScript + Vite 6 + Pinia | `galaxy/web/src/main.ts` | 开发代理 `/api` → `9800` |
| 构建编排 | `scripts/`、`b2f.js`、根 `package.json` | Node.js ESM | `scripts/build.mjs`、`scripts/build-desktop.mjs` | `dist/`、项目根目录安装包 |
| Windows 安装器 | `front/scripts/build-installer.cjs`、`IS6/`、`front/src-tauri/installer/` | Inno Setup 6 | `pnpm run inno` | `DeEarthX-V4_x64-setup.exe` |
| 内嵌 DSH 素材 | `模板/`、`front/src-tauri/resources/`、`scripts/embed-dsh.mjs`、`scripts/patch-dsh.mjs` | DSH/Node 运行时 + 插件 | `scripts/embed-dsh.mjs` | 约 580 MB 安装包增量 |
| AI 模式提示词 | `prompts/ai-mode.md` | Markdown | `scripts/patch-dsh.mjs` 在构建期写入 DSH presets 的 `persona.prefix` | — |

### 1.2 三类包管理边界（容易踩坑）

- 根 `pnpm-workspace.yaml` **只包含** `front`；根 `pnpm install` 不会安装 `galaxy/web`。
- `galaxy/web` 是**独立**项目，依赖安装/构建在 `galaxy/web` 目录内用 npm/pnpm 完成。
- `backend-net` 使用解决方案 `backend-net/DeEarthX.slnx`；`galaxy` 使用独立解决方案 `galaxy/Galaxy.slnx`。
- 当前工作树中尚未纳入 Git 的主要新增内容：`scripts/`、`prompts/`、`backend-net/src/DeEarthX.Web/Ai/`、`backend-net/src/DeEarthX.Web/Dsh/`、`front/src/utils/aiApi.ts`、`front/src/utils/dshApi.ts`、`front/src/views/AiView.vue`、`front/src/views/DshView.vue`、`galaxy/src/Galaxy.Auth/*Middleware.cs`、`模板/`、`front/src-tauri/resources/`。修改前先 `git status`，不要把这些未提交内容当成可随意重建的生成物。

---

## 2. 环境与依赖

### 2.1 仓库声明的版本基线

| 工具 | 要求 | 依据 |
|---|---|---|
| .NET SDK | 10.0.x | `backend-net/Directory.Build.props`、`galaxy/Directory.Build.props`、CI |
| Node.js | 24.14.0（CI 固定；README 写 24+） | `.github/workflows/build.yml`、`README.md`「环境要求」 |
| pnpm | 9（CI）；`pnpm-lock.yaml` 为 `lockfileVersion: '9.0'` | `.github/workflows/build.yml`、`pnpm-lock.yaml` |
| Rust | stable（Tauri 2） | `.github/workflows/build.yml`、`front/src-tauri/Cargo.toml` |
| Inno Setup 6 | Windows 安装包步骤需要 `IS6/ISCC.exe` | `front/scripts/build-installer.cjs` |
| UPX | 可选，仅体积优化 | `scripts/upx.mjs`、`scripts/build.mjs` |
| Java | 运行「开服模式」/相关接口时需要；构建与类型检查不需要 | `README.md`「系统要求」、`backend-net/src/DeEarthX.Infrastructure/Java/` |
| Tauri Linux 系统库 | `pkg-config libwebkit2gtk-4.1-dev libgtk-3-dev libsoup-3.0-dev` | `README.md`「开发」 |

### 2.2 当前工作区实测（2026-10-24）

| 工具 | 实测版本 | 备注 |
|---|---|---|
| OS | Ubuntu 26.04.1 LTS x86_64 | — |
| .NET SDK | `10.0.113` | 可编译 `backend-net` 与 `galaxy` |
| Node.js | `v22.22.1` | **低于 CI 固定版本 24.14.0**；本机可运行前端类型检查/构建（检查结果见 §3.6），但发布构建应以 24.14.0 为准 |
| pnpm | `10.34.7` | 高于 CI 的 pnpm 9；未重新生成 lockfile |
| npm | `9.2.0` | 供 `galaxy/web` 使用 |
| Rust / Cargo | `1.99.1` | 已安装；本机未执行 Tauri 打包 |
| Python | `3.14.4` | `tools/deearthx-crypto.py` 依赖 `colorama`，本机**未安装** |
| Java | 未安装 | 不影响构建与 `vue-tsc`/`dotnet build` |
| PowerShell | 未安装 | `tools/smoke-test.ps1` 在本机不可运行 |
| zip / tar / curl | 已安装 | `scripts/build.mjs` 的归档依赖 |

> 结论：本机可用于**编译与类型检查**；发布级构建（Node 24.14.0、Windows 安装器、Tauri 打包）需在满足 §2.1 的环境或 CI 中完成。

### 2.3 只读 / 受限环境

`scripts/lib/build-env.mjs` 会在 `$HOME` 缓存目录不可写时，把以下缓存重定向到**工作区内**（对普通开发机无副作用）：

- `XDG_CACHE_HOME=.cache`、`TMPDIR=.tmp`、`XDG_RUNTIME_DIR=.xdg-runtime`
- `CARGO_HOME=.cargo`、`DOTNET_CLI_HOME=.dotnet-cli`、`NUGET_PACKAGES=.nuget`

因此：

- 通过 `node scripts/build.mjs` / `node scripts/build-desktop.mjs` 构建时通常无需手动设置。
- **直接**执行 `dotnet` 命令时，受限环境可能因 `~/.nuget` 只读而失败。实测可用的手动方式：

  ```bash
  NUGET_PACKAGES="$PWD/.nuget" DOTNET_CLI_HOME="$PWD/.dotnet-cli" \
    dotnet build galaxy/Galaxy.slnx -c Release --nologo
  ```

- `NU1900`（获取 NuGet 漏洞数据失败、Read-only file system）是受限环境下的**警告**，不导致构建失败；不要把它当成代码错误。

### 2.4 依赖安装

```bash
# 根目录：仅安装 front 工作区依赖（galaxy/web 不在 workspace 内）
pnpm install

# galaxy/web 独立安装
cd galaxy/web && pnpm install     # 或 npm install
```

网络不可用时：`pnpm install`、`scripts/embed-dsh.mjs` 下载 Node 分发、Linux AppImage 打包下载 `linuxdeploy` 均会受影响；后两者失败时脚本会降级跳过（见脚本注释），不要把它们当成必须成功的步骤。

---

## 3. 常用命令

> 标注「已验证」的命令在当前工作区实际执行过；「未端到端」表示命令与脚本已核对，但受环境限制未在本机跑完。

### 3.1 开发

```bash
# 前端 Vite 开发服务器（9888，strictPort）
cd front && pnpm run dev

# Tauri 开发模式（Vite + Tauri 窗口；读取 front/src-tauri/tauri.conf.json）
cd front && pnpm run tauri-dev

# 后端开发模式（默认 37019）
cd backend-net && dotnet run --project src/DeEarthX.Web
```

### 3.2 校验（CI 同款优先）

```bash
# 前端类型检查（CI 的 check job 使用等价命令；当前工作树有 1 个已知错误，见 §3.6）
cd front && pnpm run typecheck

# 后端编译
dotnet build backend-net/DeEarthX.slnx -c Release --nologo

# Galaxy Web 类型检查
cd galaxy/web && pnpm exec vue-tsc --noEmit

# Galaxy 后端编译（受限环境需带 $PWD/.nuget 等，见 §2.3）
NUGET_PACKAGES="$PWD/.nuget" DOTNET_CLI_HOME="$PWD/.dotnet-cli" \
  dotnet build galaxy/Galaxy.slnx -c Release --nologo
```

### 3.3 构建

根目录 `package.json` 脚本：

```bash
# 跨平台后端发行包（4 个目标，产出 dist/ 并汇总到根目录）
pnpm run build:dist
pnpm run build:dist:force       # 忽略缓存
pnpm run build:dist:tauri       # 附带 Linux Tauri 桌面包尝试
pnpm run build:backend          # = node scripts/build.mjs <4 个目标>

# 等价于 node scripts/build.mjs，可指定目标
node scripts/build.mjs
node scripts/build.mjs linux-standalone windows-runtime
node scripts/build.mjs --force

# 桌面应用构建（后端 -> 重命名 -> UPX -> Tauri -> 安装器；按平台分支）
pnpm run build                  # = build:with-runtime，包含内置 Node
pnpm run build:no-runtime       # 不含 Node.js（DSH 代码仍保留）
DEEARTHX_SKIP_DSH=1 pnpm run build   # 跳过 DSH 内嵌

# 单独步骤
pnpm run backend                # dotnet publish -> backend-net/publish
pnpm run rename-backend         # DeEarthX.Web[.exe] -> core[.exe]
pnpm run upx                    # 可选压缩
pnpm run back2front             # 后端 -> front/src-tauri/binaries
pnpm run tauri                  # cd front && pnpm run tauri build
pnpm run back2target            # 后端 -> front/src-tauri/target/release
pnpm run inno                   # Inno Setup（仅 Windows，且需要 ISCC.exe）
```

平台差异（源码注释与脚本分支可验证）：

- Linux 下 `scripts/build-desktop.mjs` 先打 `deb`，再尝试 `appimage`；appimage 失败仅告警。
- Windows 下走 Tauri `.exe` → Inno Setup → 移动到根目录并 zip。
- UPX 缺失或架构不匹配时跳过，不阻断构建。
- `scripts/build.mjs` 的增量缓存文件是根目录 `.build-cache.json`（已 gitignore）。

### 3.4 Galaxy

```bash
# 后端（9800，静态文件来自 galaxy/wwwroot）
NUGET_PACKAGES="$PWD/.nuget" DOTNET_CLI_HOME="$PWD/.dotnet-cli" \
  dotnet run --project galaxy/Galaxy.csproj

# Web 开发（-p 9800 由 vite 代理）
cd galaxy/web && npm run dev

# Web 类型检查 + 构建（输出 galaxy/web/dist；仓库未提供自动复制到 wwwroot 的脚本）
cd galaxy/web && npm run build

# 容器构建 / 运行
docker build -t galaxy galaxy/
docker run --rm -p 9800:9800 galaxy
```

> 注意：`galaxy/Dockerfile` 会 `COPY appsettings.Development.json`，而该文件被根 `.gitignore` 的 `**/appsettings.Development.json` 规则忽略、未入库；干净检出下需先创建该文件，否则 `docker build` 会失败。

### 3.5 辅助工具

```bash
# 插件加密/解密（需要 colorama；本机未安装）
python3 tools/deearthx-crypto.py --help

# 后端 API 冒烟测试（Windows PowerShell 5.1；本机无 PowerShell，不可运行）
powershell -ExecutionPolicy Bypass -File tools/smoke-test.ps1
```

### 3.6 当前工作树的已知校验状态（2026-10-24）

| 命令 | 结果 |
|---|---|
| `cd front && pnpm run typecheck` | **失败**：`src/App.vue(467,50): error TS2554: Expected 0 arguments, but got 1` |
| `cd front && pnpm run build` | 通过（有 chunk > 600 kB 的体积警告） |
| `dotnet build backend-net/DeEarthX.slnx -c Release` | 通过，0 error，18 个 `NU1900` 警告 |
| `cd galaxy/web && pnpm exec vue-tsc --noEmit` | 通过 |
| `NUGET_PACKAGES=... dotnet build galaxy/Galaxy.slnx` | 通过；不带 `NUGET_PACKAGES` 时在受限环境因 `~/.nuget` 只读失败 |
| `node --check` 各 `scripts/*.mjs` 与 `b2f.js` | 通过 |

> `App.vue` 的 `TS2554` 来自未提交改动：`notification.destroy(key)`（ant-design-vue 的类型签名不接受参数）。CI 的 check job 会因此失败，提交前必须修复或说明。

---

## 4. 代码与工程约定

### 4.1 C# 后端

- 目标框架 `net10.0`，`Nullable=enable`、`ImplicitUsings=enable`、`LangVersion=latest`（`backend-net/Directory.Build.props`）。
- 命名空间与项目同名（`DeEarthX.*`、`Galaxy.*`）；新项目需同时加入对应 `.slnx`，并由 `DeEarthX.Web.csproj` 引用。
- 依赖注入按项目提供 `ServiceCollectionExtensions.AddDeEarthX<模块>`；在 `Program.cs` 集中调用。示例：`AddDeEarthXDearth()`、`AddAiMode()`、`AddDshMode()`。
- HTTP 接口使用 Minimal API：
  - 历史/主路由集中在 `Program.cs` 的 `RegisterRoutes`；
  - 新模块可仿照 `backend-net/src/DeEarthX.Web/Ai/AiModeRoutes.cs`、`backend-net/src/DeEarthX.Web/Dsh/DshRoutes.cs`，提供 `AddXxx` + `MapXxxRoutes` 扩展方法；
  - 统一传入 `DeEarthXJsonOptions.Default` 派生的 `jsonOpts`，响应惯例为 `{ status, message?, data? }`；错误用 `status >= 400` + `message`。部分历史端点直接返回对象/数组，修改时沿用所在区域既有写法。
  - 处理请求时接收 `CancellationToken`，日志通过 `ILogService`，不要直接 `Console.WriteLine` 记录业务错误。
- 数据/配置路径统一走 `IAppDirectoryProvider`（`backend-net/src/DeEarthX.Infrastructure/AppDirectoryProvider.cs`），不要自行拼接 `AppData` 路径。
- 注释与用户可见错误消息以中文为主；保留现有 XML 文档注释风格。
- 插件系统：`DeEarthX.Plugins` 的清单/钩子协议见运行时生成的 `PluginTemplateGenerator` 文档与 `Models/PluginManifest.cs`；修改协议需兼容已有插件。

### 4.2 Vue / TypeScript 前端

- `strict: true`，且开启 `noUnusedLocals`、`noUnusedParameters`（`front/tsconfig.json`）——未使用变量会直接导致 `vue-tsc` 失败。
- 组件统一 `<script setup lang="ts">` + Composition API；路由按需异步导入（`front/src/utils/router.ts`）。
- 别名 `@` → `front/src`（`vite.config.ts`、`tsconfig.json`）。
- Tailwind CSS 4 使用 `prefix(tw)`（`front/src/tailwind.css`），类名写作 `tw:...`。
- 样式/组件库：Ant Design Vue 4；全局消息/通知使用 `ant-design-vue`。
- HTTP：
  - 通用请求走 `front/src/utils/api.ts`（`get`、`postJson`、`ApiError`、`describeError`），基址来自 `VITE_API_HOST` / `VITE_API_PORT`，默认 `localhost:37019`；
  - AI 相关走 `front/src/utils/aiApi.ts`，DSH 相关走 `front/src/utils/dshApi.ts`，插件走 `front/src/utils/pluginApi.ts`；新增模块不要再造第三套请求封装。
- 状态：`front/src/stores/` 使用 Vue `ref`/`computed` 的轻量模块（**前端未使用 Pinia**；Galaxy Web 才使用 Pinia）。
- 多语言：`front/lang/*.json`，`zh_cn` 是回退语言（`front/src/utils/i18n.ts` 的 `fallbackLocale: 'zh_cn'`）。新增文案至少写入 `zh_cn`，并尽量同步 `en_us`；其余语言允许缺失并回退。
- 路由与菜单需同时维护：`front/src/utils/router.ts`、`front/src/App.vue` 的 `menuItems` 与 `handleMenuClick` 中的 `routeMap`/`selectedKeys` 逻辑。注意菜单 key `ai` 实际跳转 `/dsh`，而 `/ai` 路由仍然存在（错误提示进入的 AI 页）。

### 4.3 Galaxy

- `galaxy/Program.cs` 为单文件入口，路由同样集中在 `app.Map*` 调用处；模块化代码在 `galaxy/src/Galaxy.Core/`、`galaxy/src/Galaxy.Data/`、`galaxy/src/Galaxy.Auth/`、`galaxy/src/Galaxy.Mods/`、`galaxy/src/Galaxy.OAuth/`。
- 配置绑定 `Galaxy` 节（`galaxy/appsettings.json` → `GalaxyConfig`）；数据库为 SQLite（EF Core，默认 `galaxy.db`）。
- 安全相关约定已实现，修改时保持：
  - 默认/过短 `JwtSecret` 会在启动时轮换并写入 `galaxy-secret.key`（该文件已 gitignore）；
  - 安全响应头与限速中间件：`galaxy/src/Galaxy.Auth/SecurityHeadersMiddleware.cs`、`RateLimiterMiddleware.cs`；
  - 管理端点使用权限位（前端路由 `meta.permission`）。
- Galaxy Web：`galaxy/web/src/api/*.ts` 用 `/api` 前缀 + `Authorization: Bearer <token>`；路由权限在 `galaxy/web/src/router/index.ts` 的 `meta` 中声明。
- 静态站点：后端从 `galaxy/wwwroot` 提供 `index.html`（`UseDefaultFiles`/`UseStaticFiles`/`MapFallbackToFile`）。`galaxy/web` 构建输出到 `galaxy/web/dist`，**仓库没有自动拷贝到 `galaxy/wwwroot` 的脚本**（待补充，见 §8）。

### 4.4 构建脚本

- 根 `package.json` 为 `"type": "module"`；脚本使用 ESM `.mjs`，兼容 Windows/Linux（`shell: process.platform === 'win32'`、命令选择等）。
- 脚本应**幂等**、可重复执行，并对可选工具（UPX、appimage、DSH 源）缺失时降级告警而不是崩溃——现有脚本即按此实现。
- 增量构建依赖内容哈希（`.build-cache.json`），修改源码指纹范围时需理解 `scripts/build.mjs` 的 `backendFingerprint`/`contentFingerprint` 逻辑，避免缓存失效或错误复用。
- 归档前会先删除旧目标文件（`tarGz`/`zipDir` 注释），防止增量归档残留旧文件；不要改回追加模式。
- `scripts/embed-dsh.mjs` 与 `scripts/patch-dsh.mjs` 是**生成/改造**流程，不要手工修改 `front/src-tauri/resources/dsh/` 内的产物。

### 4.5 格式化与静态检查

- 仓库**未配置** ESLint、Prettier、EditorConfig、rustfmt 配置（根目录与 `front/` 均未发现）。没有可执行的统一格式化/ lint 命令——**待补充**。
- 当前实际的质量门禁是：`vue-tsc --noEmit`（前端/Galaxy Web）、`dotnet build`（后端）。代码风格以相邻文件为准。

---

## 5. 版本、产物与发布

### 5.1 版本号需要同步的文件

发布/升版时必须**一起**修改（否则 Tauri 包、安装器、关于页会互相不一致）：

| 文件 | 字段/位置 |
|---|---|
| `package.json` | `version` |
| `front/package.json` | `version` |
| `front/src-tauri/tauri.conf.json` | `version` |
| `front/src-tauri/Cargo.toml` | `[package] version`（`front/src-tauri/Cargo.lock` 的 `dex-v4-ui` 条目由 cargo 构建时同步） |
| `front/public/version.json` | `version`、`buildTime` |
| `front/src-tauri/installer/deearthx.iss` | `#define AppVersion`、`VersionInfoVersion` |
| `front/src-tauri/installer/deearthx.nsi` | `PRODUCT_VERSION`、`VIProductVersion` |
| `b2f.js` | `b2r` 分支中硬编码的安装包路径 `.../DeEarthX-V4-Setup-<版本>.exe` |
| `README.md` | Linux 安装示例中的 `.deb` 文件名（可选，但建议同步） |

> Galaxy/`galaxy/web` 版本（`1.0.0`）与桌面应用版本独立。

### 5.2 产物与命名

- 跨平台后端发行包：`dist/DeEarthX-Core-<platform>-<rid>-<variant>.zip|.tar.gz` + `.sha256` + `dist/manifest.json`；随后由 `scripts/collect-artifacts.mjs` 复制到项目根目录。
- 桌面版 Linux：Tauri `deb`（`bundle.active.targets` 当前为 `["deb"]`），脚本另尝试 `appimage`；不含运行时变体由 `build:no-runtime` 生成 `-no-runtime` 后缀包。
- Windows：`DeEarthX-V4_x64-setup.exe` / `.zip`（CI `build` job）。
- 产物文件（`*.deb`、`*.zip`、`*.tar.gz`、`dist/`、`front/dist/`、`front/src-tauri/target/` 等）均不入库，见 `.gitignore`。

### 5.3 发布触发

- CI（`.github/workflows/build.yml`、`main.yml`）：`push` 到 `main`、`v*` 标签、`workflow_dispatch`。
- Tag 构建会通过 `softprops/action-gh-release` 创建 Release 并上传 Windows 安装包。
- **注意**：两个 workflow 名称同为 `CI/CD` 且主体近乎重复；当前 `build.yml` 额外包含 `build-cross-platform` job（该差异尚未提交）。修改 CI 时必须同时维护两者或先合并，避免重复发版/行为不一致（详见 [SKILL.md](SKILL.md) §5.2）。

---

## 6. 运行时数据、端口与环境变量

### 6.1 端口

| 端口 | 用途 | 依据 |
|---|---|---|
| `37019` | 桌面后端 HTTP / WebSocket | `DeEarthXConfig.CreateDefault()`、`.env`、`front/src/utils/api.ts` |
| `37020` | 内嵌 DSH 的 OpenAI 兼容模型桥接（固定回环） | `Program.cs`、`README.md` |
| `9888` | Vite 开发服务器（strictPort） | `front/vite.config.ts`、`tauri.conf.json` |
| `9800` | Galaxy 服务端 | `galaxy/Program.cs`、`galaxy/Dockerfile` |

### 6.2 数据目录

- 后端数据目录由 `AppDirectoryProvider` 决定：
  - 开发/便携运行（CWD 可写且非系统安装目录，或 `DEEARTHX_DEV=1`）→ 当前工作目录；
  - 安装版 → 用户配置目录下的 `DeEarthX/`（Windows `%APPDATA%\DeEarthX`，Linux/macOS 对应配置目录）。
- 主要文件：`config.json`、`logs/deearthx-YYYY-MM-DD.log`、`plugins/`、`instance/`、`ai-config.json`、`ai-proposals.json`、`dsh-home/`（DSH 数据，可迁移）。
- Galaxy：SQLite 数据库（默认 `galaxy.db`）与 `galaxy-secret.key`，两者均不应提交。

### 6.3 常用环境变量（均有源码/脚本依据）

| 变量 | 作用 |
|---|---|
| `DEEARTHX_DEV=1` | 强制按开发/便携模式决定数据目录 |
| `DEEARTHX_PORT` / `DEEARTHX_HOST` | 覆盖后端监听端口/地址 |
| `DEEARTHX_JAVA_PATH` | 覆盖 Java 路径 |
| `DEEARTHX_MIRROR_*`、`DEEARTHX_FILTER_*`、`DEEARTHX_OAF`、`DEEARTHX_AUTO_ZIP` | 覆盖对应配置项（`ConfigService.cs`） |
| `DEEARTHX_TEMPLATES_STORE_URL` | 覆盖模板商店地址 |
| `DEEARTHX_DSH_RUNTIME` / `DEEARTHX_NODE` | 指定 DSH/Node 运行时路径 |
| `DEEARTHX_SKIP_DSH=1` | 桌面构建时跳过 DSH 内嵌 |
| `DEEARTHX_EMBED_NO_NODE=1` / `DEEARTHX_PACKAGE_NO_NODE=1` | 打包「不含 Node 运行时」变体 |
| `DEEARTHX_DSH_SOURCE`、`DEEARTHX_NODE_VERSION` | `embed-dsh.mjs` 指定 DSH 源目录/Node 版本 |
| `GALAXY_PORT` | Galaxy 监听端口 |

---

## 7. 协作与评审

### 7.1 仓库与 CI 事实

- 分支：`main`；远程 `origin` = `https://github.com/xcclycx/DeEarthX-CE.git`。
- CI 组成（`build.yml`）：
  1. `check`（windows-latest）：`.NET 10` + pnpm 9 + Node 24.14.0 → `pnpm install` → `cd front && pnpm exec vue-tsc --noEmit`；
  2. `build`（windows-latest）：后端 publish → rename → upx → back2front → tauri → back2target → inno → build2root → 上传/发布安装包；
  3. `build-cross-platform`（ubuntu-latest）：`node scripts/build.mjs` → 上传 `dist/`。
- `main.yml` 缺少第 3 个 job，其余相同（重复风险见 §5.3）。
- 仓库内**没有** `CONTRIBUTING`、PR 模板、`CODEOWNERS`、分支保护配置或评审规则文档——相关流程**待补充**。可验证的硬约束只有：CI check 通过、产物不入库、版本号同步。

### 7.2 评审检查清单（基于仓库可验证事实）

1. `cd front && pnpm run typecheck` 通过（当前工作树需先修复 §3.6 的错误）。
2. `dotnet build backend-net/DeEarthX.slnx -c Release` 通过；Galaxy 改动另跑 `galaxy/web` 类型检查与 Galaxy 构建。
3. 新增用户可见文案已进入 `front/lang/zh_cn.json`（并尽量 `en_us`），没有硬编码中英文到模板中。
4. 版本相关改动已按 §5.1 全量同步。
5. 没有把生成/内嵌/大体积产物（`dist/`、`front/dist/`、`front/src-tauri/resources/`、`模板/`、`.build/`、`.pnpm-store/` 等）加入提交。
6. 涉及安全边界（AI 提案审核、插件安装/加密导出、DSH 桥接、Galaxy JWT/权限）时，重点审查路径白名单、越权与凭据泄漏。
7. CI workflow 改动已在两个 workflow 间保持一致（或明确删除其一）。
8. 跨平台路径/命令处理正确（Windows `core.exe` 与 Linux `core`、`tar` 与 zip/powershell 分支）。

### 7.3 敏感与合规

- 根 `LICENSE` 为 **AGPL-3.0**。`模板/deepseek-harness/`、`模板/dsh-our-free-model/` 为第三方项目，各有自己的 `LICENSE`；再分发/修改前需分别确认其许可证，不能默认与本仓库一致。
- `backend-net/src/DeEarthX.Web/appsettings.json` 中已存在 Galaxy API Key（历史入库内容）。不要在日志、回复或新文档中扩散；如需轮换，需同步部署配置。
- AI 模式的「人工审核」是产品安全设计（提案写入 `ai-proposals.json`，通过后才落盘/下载，且有应用数据目录路径白名单）；改动相关代码时不得绕过。

---

## 8. 待补充（仓库中缺失或无法验证）

- **提交信息规范**：无文档，历史仅有 `first commit`；未定义 type/scope 或语言要求。
- **PR/评审流程**：无 PR 模板、`CONTRIBUTING`、`CODEOWNERS`、分支保护配置；评审人规则、合并策略待补充。
- **自动化测试策略**：`backend-net`、`front`、`galaxy` 均无测试项目/测试脚本；只有面向运行中后端的 `tools/smoke-test.ps1`（Windows）。单元/集成测试的框架与门禁待补充。
- **第三方内置测试**：`模板/deepseek-harness/` 内自带测试套件属于 vendored 项目，不参与本仓库构建门禁；不要用根目录命令去运行它。
- **Windows 安装器可复现性**：`IS6/` 当前没有 `ISCC.exe`（`front/scripts/build-installer.cjs` 需要它）；且根 `.gitignore` 的 `*.exe` 会忽略 `ISCC.exe`，若需入库要加例外。README 所称「内置于 IS6/」与当前检出不一致。
- **Galaxy Web 部署步骤**：`galaxy/web` 构建到 `galaxy/web/dist`，但无脚本复制到 `galaxy/wwwroot`；发布流程待补充。
- **lint/格式化工具**：仓库未配置 ESLint/Prettier/EditorConfig/rustfmt。
- **Node 版本统一**：CI 固定 24.14.0，本机为 22.22.1；项目未提供 `.nvmrc`/`engines`，是否允许 Node 22 未定义。
- **性能/兼容性基线**：README 声明支持 Minecraft 1.16.5 → 最新版，但仓库无对应自动化回归用例。

---

## 9. 相关文档与入口

- 用户文档：[README.md](README.md)、[README.en.md](README.en.md)
- AI 编辑手册：[SKILL.md](SKILL.md)
- 根构建脚本：`package.json`、`scripts/build.mjs`、`scripts/build-desktop.mjs`、`b2f.js`
- 后端入口：`backend-net/src/DeEarthX.Web/Program.cs`
- 前端入口：`front/src/main.ts`、`front/src/App.vue`、`front/src/utils/router.ts`
- 桌面壳：`front/src-tauri/src/lib.rs`、`front/src-tauri/tauri.conf.json`
- Galaxy 入口：`galaxy/Program.cs`、`galaxy/web/src/router/index.ts`
- CI：`.github/workflows/build.yml`、`.github/workflows/main.yml`

---

### 文档核对记录（2026-10-24）

本文件中的命令/路径通过以下方式核对：阅读脚本与配置原文；执行 `dotnet build backend-net/DeEarthX.slnx`、`cd front && pnpm run typecheck`、`cd front && pnpm run build`、`cd galaxy/web && pnpm exec vue-tsc --noEmit`、带 `NUGET_PACKAGES` 的 `dotnet build galaxy/Galaxy.slnx`；对 `scripts/*.mjs`、`b2f.js` 执行 `node --check`；用 `git status`/`git ls-files` 确认提交与忽略状态。未端到端执行的构建步骤已在该命令处注明。
