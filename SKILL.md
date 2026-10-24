# SKILL.md — AI 编辑 DeEarthX-CE 的操作手册

> 本文件只写「怎么安全地改」：修改前的检查、定位方法、分场景操作步骤、修改后的校验、风险与禁止事项。
> 环境版本、常用命令全集、代码风格与协作约定见 [AGENTS.md](AGENTS.md)（下文以 `AGENTS §x` 引用）；两文件不重复。
>
> 文中以 `<...>` 表示需替换为实际值的参数（如 `<关键词>`、`<文件>`），不是未完成内容。
>
> 事实基线：2026-10-24，仓库处于 **dirty** 状态（大量未提交改动）。每次动手前以 `git status` 的实时结果为准。

---

## 1. 修改前必须检查（按顺序）

1. **确认工作树状态**（本仓库不是 clean 状态，直接改可能覆盖别人未提交的工作）：

   ```bash
   git status --short
   git diff --stat
   git diff -- <你准备修改的文件>
   ```

   重点确认这些未提交内容是否与你的任务相关：`scripts/`、`prompts/`、`backend-net/src/DeEarthX.Web/Ai/`、`backend-net/src/DeEarthX.Web/Dsh/`、`front/src/views/AiView.vue`、`front/src/views/DshView.vue`、`front/src/utils/aiApi.ts`、`front/src/utils/dshApi.ts`、`galaxy/src/Galaxy.Auth/*Middleware.cs`、`模板/`、`front/src-tauri/resources/`、`galaxy/web/src/stores/theme.ts`。

2. **读约定**：至少读 [AGENTS.md](AGENTS.md) 的 §2（环境）、§3.6（当前已知校验状态）、§5（版本号）、§7（评审与敏感项）。

3. **确认改的是哪个子系统**，并读对应入口/相邻实现（见 §2 定位地图）。不要跨子系统「顺手重构」。

4. **确认是否涉及版本号**：只要改动会影响安装包/关于页/构建产物版本，按 [AGENTS.md](AGENTS.md) §5.1 全量同步；不要只改一处。

5. **确认是否涉及生成物**：目标是源码还是生成产物？生成物见 §5.1 禁止清单；若必须重新生成，应改生成脚本/源模板后重跑脚本，而不是直接编辑产物。

6. **搜索既有实现，避免重复造轮子**：

   ```bash
   # 后端是否已有同类路由/服务
   grep -rn "MapGet\|MapPost" backend-net/src/DeEarthX.Web | grep -i "<关键词>"
   # 前端是否已有同类 API 封装/组件/文案 key
   grep -rn "<关键词>" front/src front/lang
   # Galaxy 后端/前端
   grep -rn "<关键词>" galaxy/Program.cs galaxy/web/src
   ```

7. **检查是否有并发进程/构建在写同一产物**：后端可能占用 `37019`/`37020`，Tauri/`dist` 构建可能正在写 `front/src-tauri/target`、`dist/`。必要时先确认：

   ```bash
   ss -tln | grep -E '37019|37020|9800|9888' || true
   ```

---

## 2. 定位地图（任务 → 首先打开的文件）

| 你要改的东西 | 先读/先查的文件 |
|---|---|
| 后端 HTTP 接口、路由、启动流程 | `backend-net/src/DeEarthX.Web/Program.cs`（`RegisterRoutes`）、`backend-net/src/DeEarthX.Web/Ai/AiModeRoutes.cs`、`backend-net/src/DeEarthX.Web/Dsh/DshRoutes.cs` |
| 后端某个领域的实现 | `backend-net/src/DeEarthX.<模块>/`；DI 入口是对应 `ServiceCollectionExtensions.cs` |
| 配置项/默认值 | `backend-net/src/DeEarthX.Core/Configuration/DeEarthXConfig.cs`、`backend-net/src/DeEarthX.Infrastructure/ConfigService.cs` |
| 数据目录/路径规则 | `backend-net/src/DeEarthX.Infrastructure/AppDirectoryProvider.cs` |
| 前端页面/菜单/路由 | `front/src/utils/router.ts`、`front/src/App.vue`（`menuItems`、`handleMenuClick`/`routeMap`）、目标 `front/src/views/*.vue` |
| 前端请求/错误处理 | `front/src/utils/api.ts`；专项：`front/src/utils/aiApi.ts`、`front/src/utils/dshApi.ts`、`front/src/utils/pluginApi.ts` |
| 前端状态 | `front/src/stores/*.ts`（`ref`/`computed` 轻量模块，无 Pinia） |
| 多语言文案 | `front/lang/zh_cn.json`（基线）与 `front/lang/en_us.json`；配置见 `front/src/utils/i18n.ts` |
| 桌面壳（启动/结束后端、窗口） | `front/src-tauri/src/lib.rs`、`front/src-tauri/capabilities/default.json`、`front/src-tauri/tauri.conf.json` |
| 打包/构建流程 | `package.json`、`scripts/build.mjs`、`scripts/build-desktop.mjs`、`scripts/lib/build-env.mjs`、`b2f.js`、`front/scripts/build-installer.cjs` |
| AI 模式（提案审核、模型代理） | `backend-net/src/DeEarthX.Web/Ai/*.cs`、`front/src/views/AiView.vue`、`front/src/utils/aiApi.ts`、`prompts/ai-mode.md` |
| DSH 内嵌（启动、历史、主题、插件识别） | `backend-net/src/DeEarthX.Web/Dsh/*.cs`、`front/src/views/DshView.vue`、`front/src/utils/dshApi.ts`、`scripts/embed-dsh.mjs`、`scripts/patch-dsh.mjs` |
| Galaxy 后端 | `galaxy/Program.cs`、`galaxy/src/Galaxy.Core/`、`galaxy/src/Galaxy.Data/`、`galaxy/src/Galaxy.Auth/`、`galaxy/src/Galaxy.Mods/`、`galaxy/src/Galaxy.OAuth/` |
| Galaxy Web | `galaxy/web/src/router/index.ts`、`galaxy/web/src/api/*.ts`、`galaxy/web/src/views/*.vue`、`galaxy/web/src/stores/*.ts` |
| CI | `.github/workflows/build.yml` 与 `.github/workflows/main.yml`（两者需同步，见 §5.2） |

> `front/src/App.vue`（约 940 行）与 `backend-net/src/DeEarthX.Web/Program.cs`（约 1290 行）是大文件：用符号/字符串定位（`grep -n`）后只读相关片段，不要整文件重写。

---

## 3. 分场景修改方法

### 3.1 后端：新增或修改 HTTP 接口

1. 判断归属：
   - 属于主流程（`/start`、`/config/*`、`/plugins/*`、`/templates/*` 等）→ 在 `Program.cs` 的 `RegisterRoutes` 内按现有风格添加；
   - 独立领域（AI、DSH）→ 在对应 `*Routes.cs` 中扩展 `MapXxxRoutes`，不要在 `Program.cs` 堆新逻辑。
2. 新增服务/状态：在对应项目的 `ServiceCollectionExtensions.AddDeEarthX<模块>` 注册（单例优先，与相邻实现一致），由 `Program.cs` 调用。
3. 保持既有惯例：
   - 传 `jsonOpts`（`DeEarthXJsonOptions.Default` 派生）；
   - 成功 `{ status = 200, data = ... }`，失败 `{ status = 4xx/5xx, message = "..." }`；命令行/文件操作建议附可执行的中文错误说明；
   - 异步方法接收 `CancellationToken`，日志用 `ILogService`；
   - 文件路径通过 `IAppDirectoryProvider` 或既有配置服务获取。
4. 新增项目时：同时更新 `backend-net/DeEarthX.slnx`，并在 `backend-net/src/DeEarthX.Web/DeEarthX.Web.csproj` 加 `ProjectReference`。
5. 兼容性：旧前端/旧版本可能仍在调用；删除或改签名字段前先 `grep` 全仓库调用点（`front/src`、`backend-net`、`galaxy`）。

### 3.2 前端：新增页面 / 菜单项 / 交互

按以下顺序一次改完，缺一处就会出现「菜单能点但 404 / 页面没文案」：

1. 在 `front/src/views/` 下新建页面组件（`<script setup lang="ts">`，参考同目录相邻 View 的写法）。
2. 在 `front/src/utils/router.ts` 添加路由，懒加载写法沿用文件内其他路由的 `() => import(...)` 形式。
3. 在 `front/src/App.vue` 的 `menuItems` 中添加菜单项；在 `handleMenuClick` 的 `routeMap` 中添加 key→path 映射；如有路由高亮逻辑，检查 `selectedKeys` 是否需要同步。
4. 在 `front/lang/zh_cn.json` 添加 `menu.*` 与页面文案 key（建议同步 `en_us`）；模板中使用 `t('...')`，不要硬编码中文。
5. 接口调用：优先复用 `front/src/utils/api.ts` 的 `get`/`postJson`；AI/DSH/插件分别用已有 `front/src/utils/aiApi.ts`、`front/src/utils/dshApi.ts`、`front/src/utils/pluginApi.ts`。
6. 注意既有特殊映射：菜单 key `ai` 实际跳转 `/dsh`；`/ai` 路由仍存在（错误提示跳转的 AI 页）。改动 AI 入口时要同时确认 `/ai` 与 `/dsh` 两个页面。

### 3.3 多语言（i18n）

- 基线：`front/lang/zh_cn.json`；回退：`front/src/utils/i18n.ts` 的 `fallbackLocale: 'zh_cn'`。
- 新增 key 至少写 `zh_cn`，尽量写 `en_us`；其余语言可缺失（会回退），不要在代码里硬编码中文兜底。
- 手工编辑 JSON，保持 2 空格缩进与现有 key 分段顺序；改完做 JSON 解析校验：

  ```bash
  node -e "JSON.parse(require('fs').readFileSync('front/lang/zh_cn.json','utf8')); console.log('ok')"
  ```

- `front/scripts/update-lang.cjs` 是一次性历史维护脚本（会批量重写文案），**不要当作日常格式化工具运行**；确需运行前先提交或另存当前改动，运行后逐项核对 `git diff`。

### 3.4 后端：插件系统

- 清单/能力模型：`backend-net/src/DeEarthX.Plugins/Models/PluginManifest.cs`；抽象：`backend-net/src/DeEarthX.Plugins/Abstractions/`；钩子：`backend-net/src/DeEarthX.Plugins/Hooks/`。
- 修改插件协议/钩子事件时，同步检查（以下除注明外均位于 `backend-net/src/DeEarthX.Plugins/`）：
  - `PluginHookDispatcher.cs`、`PluginProcessRunner.cs`、`Hooks/IPluginHookExecutor.cs`；
  - `PluginTemplateGenerator.cs`（生成给插件作者的脚手架与 `PLUGIN_API.md`，协议文档在这里）；
  - 前端 `front/src/views/PluginsView.vue`、`front/src/views/PluginDetailView.vue`、`front/src/utils/pluginApi.ts`；
  - 加密导出/导入：`tools/deearthx-crypto.py` 与后端 `/plugins/export-encrypted`、`/plugins/install-encrypted`。
- 兼容性：已安装插件在用户数据目录 `plugins/`，任何破坏性协议变更都要考虑旧插件降级/报错提示，而不是静默失效。

### 3.5 AI 模式与内嵌 DSH（高风险区）

分两层理解，不要混淆：

| 层 | 源码位置 | 说明 |
|---|---|---|
| AI 模式（提案审核 / 模型代理 / 配置） | `backend-net/src/DeEarthX.Web/Ai/`、`front/src/views/AiView.vue`、`front/src/utils/aiApi.ts`、`prompts/ai-mode.md` | 后端生成待审核提案（`ai-proposals.json`），前端逐条审批；模型可走免费池或自定义 OpenAI 兼容 API |
| 内嵌 DSH（DeepSeek Harness） | `backend-net/src/DeEarthX.Web/Dsh/`、`front/src/views/DshView.vue`、`front/src/utils/dshApi.ts`、`scripts/embed-dsh.mjs`、`scripts/patch-dsh.mjs` | 桌面端内嵌 DSH 运行时；模型桥接固定 `http://127.0.0.1:37020/ai/v1`，默认 `provider=deearthx`、`model=kilo-auto/free` |

必须遵守：

1. **不要手工编辑** `front/src-tauri/resources/dsh/` 或其 `node_modules/@deepseek-ai/*` 中的文件——它们由 `scripts/embed-dsh.mjs` 复制、由 `scripts/patch-dsh.mjs` 在构建期改造（重复执行为幂等，只替换 `# >>> deearthx ... >>>` 标记块）。
2. 要改 DSH 的默认模型/桥接地址/语音/Key 引导：改 `scripts/patch-dsh.mjs`，并确认与后端 `backend-net/src/DeEarthX.Web/Ai/AiProxyRoutes.cs`、`backend-net/src/DeEarthX.Web/Program.cs` 的回环端口逻辑一致；不要只改一边。
3. 要改免费模型插件：源在 `模板/dsh-our-free-model/`（`embed-dsh.mjs` 复制到 `front/src-tauri/resources/dsh-plugins/dsh-our-free-model`）。修改源后重新执行内嵌（或完整构建），不要直接改 `front/src-tauri/resources/dsh-plugins/` 下的副本。
4. **不得绕过人工审核**：提案必须先落 `ai-proposals.json`，审批通过才写文件/下载模组；路径必须在应用数据目录白名单内。相关逻辑在 `backend-net/src/DeEarthX.Web/Ai/AiProposalStore.cs`、`backend-net/src/DeEarthX.Web/Ai/AiAgentService.cs`。
5. 模型桥接属于跨进程契约：端口 `37020`、OpenAI 兼容路径 `/ai/v1/models`、`/ai/v1/chat/completions`、免费池降级链由 `backend-net/src/DeEarthX.Web/Ai/AiProxyRoutes.cs` 实现；改契约必须同时验证 DSH 侧配置（`scripts/patch-dsh.mjs`）和前端 AI 页。

### 3.6 构建/打包脚本

- 根脚本是 **ESM**（`package.json` `"type": "module"`）；`scripts/*.mjs` 用 `node` 直接跑，不要改成 CommonJS。
- 保持跨平台分支：Windows 的 `core.exe`/`powershell`/`zip`，Linux 的 `core`/`tar`/`zip`；改动后用 `node --check` 至少做语法校验。
- 保持容错语义：UPX 缺失、AppImage 无网络、DSH 源缺失时应**告警并降级**，而不是让整个构建失败（现有脚本按此设计）。
- 增量缓存（`.build-cache.json`）与「归档前删旧文件」逻辑不要删除；改指纹范围会影响是否触发重建，需在 PR 说明中写清楚。
- 涉及 DSH 打包体积时，确认变体语义：默认含 Node；`--no-node`/`DEEARTHX_PACKAGE_NO_NODE=1` 生成 `-no-runtime` 包；`DEEARTHX_SKIP_DSH=1` 完全不内嵌。

### 3.7 Galaxy（后端 + Web）

- 后端：路由在 `galaxy/Program.cs`；业务在 `galaxy/src/Galaxy.*`；配置类 `galaxy/src/Galaxy.Core/GalaxyConfig.cs`；数据库 `galaxy/src/Galaxy.Data/GalaxyDbContext.cs`。
- 新增接口沿用现有风格：`app.MapGet/Post/Put/Delete("/api/...")`、`HttpContext` 取当前用户/权限、`JsonSerializer` 默认选项。
- 安全：不要移除 `SecurityHeadersMiddleware`、`RateLimiterMiddleware`、JWT 强密钥轮换逻辑；权限位与前端 `meta.permission` 要同步（`galaxy/web/src/router/index.ts`）。
- Web：API 封装在 `galaxy/web/src/api/*.ts`，axios `baseURL: '/api'`，401 会清理 token 并跳 `/login`；状态用 Pinia。新增页面同时更新 `galaxy/web/src/router/index.ts` 与 `galaxy/web/src/components/AppLayout.vue` 导航。
- 静态部署缺口：`npm run build` 输出 `galaxy/web/dist`，但仓库没有复制到 `galaxy/wwwroot` 的脚本；若需发布，手工复制并核对（此流程**待补充**，见 AGENTS §8）。

### 3.8 版本号 / 发布相关

按 [AGENTS.md](AGENTS.md) §5.1 的文件清单全量修改。改完做一致性检查：

```bash
grep -n '"version"' package.json front/package.json front/src-tauri/tauri.conf.json front/public/version.json
grep -n '^version' front/src-tauri/Cargo.toml
grep -n 'AppVersion\|VersionInfoVersion' front/src-tauri/installer/deearthx.iss
grep -n 'PRODUCT_VERSION\|VIProductVersion' front/src-tauri/installer/deearthx.nsi
grep -n 'DeEarthX-V4-Setup' b2f.js
```

注意 `b2f.js` 的 `b2r` 分支硬编码了安装包文件名，版本不同步会导致 Windows 打包最后一步找不到文件。

### 3.9 依赖变更

- 前端依赖：只在根目录/`front` 用 pnpm 管理；不要引入 npm `package-lock.json`（`.gitignore` 已忽略根 `package-lock.json`）。
- 不要无理由升级 Node/pnpm 大版本或重生成 `pnpm-lock.yaml`（CI 固定 pnpm 9、Node 24.14.0）。
- .NET 依赖：修改对应 `.csproj` 的 `PackageReference`；新增项目同步 `.slnx`。
- Galaxy Web 是独立依赖树（`galaxy/web`），其变更不要混入根 `pnpm-lock.yaml`。

### 3.10 文档更新

- 用户可见行为/命令变化：同步 `README.md` 与 `README.en.md`（README 是双语链接关系，英文版可能滞后，但不要制造矛盾）。
- 工程约定变化：更新 [AGENTS.md](AGENTS.md)；AI 操作流程变化：更新本文件。两文件互相引用，不要复制整段内容。

---

## 4. 修改后必须执行的校验

> 完整命令与当前基线见 [AGENTS.md](AGENTS.md) §3。以下按「你改了什么」选择最小充分集合；全部通过后才可提交。

### 4.1 任何改动都要做

```bash
git diff --check -- <相关文件>   # 只检查本次改动；全仓库会因已跟踪的 .pnpm-store 变更报既有空白错误
git status --short               # 确认没有误加生成物
node --check <改动的 .js/.mjs>    # 改动根脚本时
```

改动 JSON（语言包、配置、`version.json`）后：

```bash
node -e "JSON.parse(require('fs').readFileSync('<文件>','utf8'))"
```

### 4.2 前端（`front/`）

```bash
cd front
pnpm run typecheck      # = vue-tsc --noEmit；CI check job 等价命令
pnpm run build          # vite build
```

**当前已知失败**：`src/App.vue(467,50): error TS2554: Expected 0 arguments, but got 1`（`notification.destroy(key)`）。CI 会因此失败；若你的任务不涉及该文件，仍应在提交说明中标注该既有失败，或顺手修复（改为 `notification.destroy()`，确认行为等价）。不要谎报 typecheck 通过。

### 4.3 后端（`backend-net/`）

```bash
dotnet build backend-net/DeEarthX.slnx -c Release --nologo
```

受限环境若因 `~/.nuget` 只读失败，使用：

```bash
NUGET_PACKAGES="$PWD/.nuget" DOTNET_CLI_HOME="$PWD/.dotnet-cli" \
  dotnet build backend-net/DeEarthX.slnx -c Release --nologo
```

需要验证接口行为时（只做只读请求，避免污染用户数据）：

```bash
cd backend-net && dotnet run --project src/DeEarthX.Web
# 另一个终端：
curl -s http://localhost:37019/version
curl -s http://localhost:37019/config/get
curl -s http://localhost:37019/ai/config
curl -s http://localhost:37019/dsh/status
# 结束后 Ctrl-C；确认端口释放：
ss -tln | grep -E '37019|37020' || true
```

### 4.4 Galaxy

```bash
cd galaxy/web && pnpm exec vue-tsc --noEmit
NUGET_PACKAGES="$PWD/.nuget" DOTNET_CLI_HOME="$PWD/.dotnet-cli" \
  dotnet build galaxy/Galaxy.slnx -c Release --nologo
```

需要运行时验证只读接口时：

```bash
NUGET_PACKAGES="$PWD/.nuget" DOTNET_CLI_HOME="$PWD/.dotnet-cli" \
  dotnet run --project galaxy/Galaxy.csproj
curl -s http://localhost:9800/api/auth/settings
```

### 4.5 构建/打包脚本或 Tauri 配置

```bash
node --check scripts/<改动文件>.mjs
node --check b2f.js
```

只有在确实需要且环境满足 [AGENTS.md](AGENTS.md) §2.1 时，才执行产物构建（会写 `dist/`、`backend-net/publish/`、`front/src-tauri/target/` 等已忽略目录）：

```bash
node scripts/build.mjs linux-runtime --force     # 单目标验证，最省时
# 或完整：pnpm run build:dist
```

不要在受限/无 Tauri 系统库环境中声称 `pnpm run build`（桌面打包）已验证通过；如实说明未端到端执行。

### 4.6 没有自动化测试可跑

仓库 `backend-net`、`front`、`galaxy` 均无测试项目；`tools/smoke-test.ps1` 需要 Windows PowerShell 且会走完整插件生命周期（创建/安装/卸载），不要在本机 Linux 环境或生产数据目录上运行。当前可做的验证就是：类型检查、编译、只读接口手测、脚本语法检查。测试策略属于**待补充**（AGENTS §8）。

---

## 5. 风险点与禁止事项

### 5.1 禁止直接编辑/提交的生成物与内嵌物

| 路径 | 原因 |
|---|---|
| `backend-net/publish/`、`backend-net/artifacts/`、任意 `bin/`、`obj/` | `dotnet publish/build` 产物 |
| `front/dist/`、`front/src-tauri/target/`、`front/src-tauri/binaries/` | Vite/Tauri/b2f 产物 |
| `front/src-tauri/resources/dsh/`、`front/src-tauri/resources/node/`、`front/src-tauri/resources/dsh-plugins/` | `embed-dsh.mjs` 生成；前两者已被 gitignore，`dsh-plugins` 未忽略（约 25 MB，误 `git add` 会进库） |
| `galaxy/**/bin/`、`obj/`、`galaxy/web/dist/` | 构建产物 |
| `galaxy/wwwroot/` 内的 `assets/*` | 已跟踪的前端构建产物；应改 `galaxy/web/src` 后重新构建，不要手改 hash 文件 |
| `dist/`、项目根 `*.deb/*.zip/*.tar.gz` | `scripts/build.mjs`/`collect-artifacts.mjs` 汇总产物 |
| `.build/`（如 `.build/node/`）、`.cache/`、`.tmp/`、`.nuget/`、`.pnpm-store/` | 本地缓存/构建环境 |
| `模板/deepseek-harness/`（约 514 MB） | vendored 第三方项目，有自己的 `AGENTS.md`；除非任务明确要求，不要修改，更不要把它纳入根构建/包管理 |

### 5.2 其他硬性禁止

- **不要 `git add -A` / `git add .`**：本仓库有 500 MB 级未跟踪目录（`模板/`、`front/src-tauri/resources/`）与大量未提交 WIP；只按明确文件路径 `git add`。
- **不要删除/回退未跟踪的 WIP 文件**（§1 第 1 步列出的那些），也不要用 `git clean -fdx`、`git reset --hard`、强制推送。
- **不要绕过 AI 审核闸门**（提案文件 + 路径白名单），不要移除 `ai-proposals.json` 的审批流程。
- **不要手改 DSH 内嵌产物**（`front/src-tauri/resources/dsh/`）；改 `scripts/patch-dsh.mjs` 并重跑；默认模型/桥接契约（`127.0.0.1:37020/ai/v1`、`deearthx`、`kilo-auto/free`）前后端要一致。
- **不要随意改默认端口**：`37019` 在前端有大量硬编码/兜底（如 `front/src/App.vue`、`front/src/views/DeEarthView.vue`、`front/src/views/GalaxyView.vue`，`front/src` 内共约 34 处相关引用），`37020` 是 DSH 写死的桥接端口；如需改，必须全仓库检索并同步 `.env`、Tauri 启动逻辑与 DSH 配置。
- **不要只改两个 CI workflow 中的一个**：`build.yml` 与 `main.yml` 都监听 `main`/`v*`，且 `build.yml` 当前多一个跨平台 job；改 CI 必须同步两者或先合并（原因见 [AGENTS.md](AGENTS.md) §5.3）。
- **不要提交密钥/凭据**：`galaxy-secret.key`、`ai-config.json`、用户插件数据等都不入库；`appsettings.json` 里已有的 Galaxy API Key 不要扩散。
- **不要把 Windows 安装器描述为可复现**：`IS6/` 当前缺少 `ISCC.exe`，`pnpm run inno` 在本检出无法成功；不要声称已验证。
- **不要改动 `AppDirectoryProvider` 的安装版/便携版判定**来图方便（会导致安装后写入只读目录、启动崩溃）；数据路径统一走它。

### 5.3 需要额外小心的安全敏感文件

- `backend-net/src/DeEarthX.Web/Ai/AiProposalStore.cs`、`backend-net/src/DeEarthX.Web/Ai/AiAgentService.cs`：路径白名单、提案审批。
- `backend-net/src/DeEarthX.Web/Dsh/DshManager.cs`、`backend-net/src/DeEarthX.Web/Dsh/DshRoutes.cs`：运行时启动、数据目录迁移、token/URL 暴露面。
- `backend-net/src/DeEarthX.Web/Ai/AiProxyRoutes.cs`：模型代理与上游凭据。
- `backend-net/src/DeEarthX.Plugins/PluginManager.cs`、`PluginValidator.cs`、`PluginProcessRunner.cs`：插件安装/执行边界。
- `galaxy/src/Galaxy.Auth/`（JWT、限速、安全头）、`galaxy/Program.cs`（管理端点权限）。
- `front/src-tauri/capabilities/default.json`：Tauri 权限白名单，新增能力要有明确用途。

---

## 6. 常见任务操作步骤（Checklist 形式）

### A. 新增一个后端只读接口

1. 在对应位置（`Program.cs::RegisterRoutes` 或 `*Routes.cs`）加 `app.MapGet`；2. 需要服务则 `AddDeEarthX*` 注册；3. 运行 `dotnet build backend-net/DeEarthX.slnx -c Release`；4. 启动后端并 `curl` 验证 JSON 结构与错误分支；5. 检查前端是否需要新 API 封装（`api.ts`）与文案。

### B. 新增一个前端页面

1. 在 `front/src/views/` 新建页面组件；2. `front/src/utils/router.ts` 加路由；3. `front/src/App.vue` 加 `menuItems` + `routeMap`（+ 高亮）；4. `front/lang/zh_cn.json`（+ `front/lang/en_us.json`）加 `menu.*`/页面文案；5. `cd front && pnpm run typecheck && pnpm run build`；6. 若页面调用新接口，按 A 同步后端。

### C. 修改现有接口的返回结构

1. `grep -rn "<字段名>" front/src backend-net galaxy` 找齐调用方；2. 优先新增字段而非改名/删除；3. 同步前端类型（若有）与空值处理；4. 后端编译 + 前端 typecheck/build；5. 在提交说明中写兼容性影响。

### D. 修改插件协议/钩子

1. 读 `backend-net/src/DeEarthX.Plugins/Models/PluginManifest.cs`、`backend-net/src/DeEarthX.Plugins/PluginHookDispatcher.cs`、`backend-net/src/DeEarthX.Plugins/PluginTemplateGenerator.cs`；2. 同步模板生成文档（`PLUGIN_API.md` 由代码生成）；3. 考虑旧插件兼容与错误提示；4. `dotnet build`；5. 若改前端展示，跑 `front` typecheck/build；6. 不要在本机用 `smoke-test.ps1` 对用户数据目录做破坏性验证。

### E. 修改 AI 模式或 DSH

1. 先读 [AGENTS.md](AGENTS.md) §6.2 数据目录与 §7.3 安全项；2. AI 侧改 `backend-net/src/DeEarthX.Web/Ai/*`、`front/src/views/AiView.vue`、`front/src/utils/aiApi.ts`；DSH 侧改 `backend-net/src/DeEarthX.Web/Dsh/*`、`front/src/views/DshView.vue`、`front/src/utils/dshApi.ts`；3. 生成期改造只改 `scripts/patch-dsh.mjs`/`scripts/embed-dsh.mjs`；4. 验证桥接契约一致（端口/路径/模型 id）；5. 前端 typecheck/build + 后端 build；6. 在真实启动中确认「未启动 DSH 时只显示历史、启动后可对话」等现有行为未被破坏。

### F. 改构建/打包流程

1. 先理解 `scripts/build.mjs`（跨平台发行包 + 缓存）与 `scripts/build-desktop.mjs`（桌面流水线）的差异；2. 保持跨平台与容错；3. `node --check`；4. 视环境跑单目标 `node scripts/build.mjs linux-runtime --force`；5. 检查产物命名/`.sha256`/`manifest.json` 与根目录收集逻辑；6. 更新 [AGENTS.md](AGENTS.md) §3/§5（若约定变化）。

### G. 升版本 / 准备发布

1. 按 [AGENTS.md](AGENTS.md) §5.1 全量改；2. 跑 §3.8 的 `grep` 校验；3. 跑前端 typecheck/build、后端 build；4. 确认 `.gitignore` 生效、无产物/密钥入库；5. 若改 CI，同步 `build.yml` 与 `main.yml`；6. 发布依赖 `v*` tag 与 CI（见 AGENTS §5.3）。

### H. 修改 Galaxy 功能

1. 后端：`galaxy/Program.cs` + `galaxy/src/Galaxy.<模块>/`；2. Web：`galaxy/web/src/api/*.ts`、`galaxy/web/src/views/*.vue`、`galaxy/web/src/router/index.ts`（`meta.permission`）；3. 跑 `galaxy/web` 类型检查与 Galaxy build；4. 不削弱 JWT/限速/安全头/权限校验；5. 数据库结构变更需考虑 `galaxy/src/Galaxy.Data/GalaxyDbInitializer.cs` 的初始化/迁移。

### I. 更新文档

1. 用户可见变更 → `README.md`（必要时 `README.en.md`）；2. 工程约定 → `AGENTS.md`；3. AI 操作流程 → 本文件；4. 不要在两份文件间复制整段内容，改用交叉引用；5. 命令/路径必须实际存在于仓库，无法验证的信息标注「待补充」。

---

## 7. 提交前检查清单

- [ ] `git status --short` 中只有本次任务相关文件；没有 `dist/`、`backend-net/publish/`、`front/src-tauri/resources/`、`模板/`、缓存目录。
- [ ] 没有 `git add -A` 带入大文件；`dsh-plugins`（约 25 MB）未被误加。
- [ ] `cd front && pnpm run typecheck`：通过，或明确记录既有失败 `App.vue(467,50)` 且与本任务无关。
- [ ] `cd front && pnpm run build`：通过（前端有改动时）。
- [ ] `dotnet build backend-net/DeEarthX.slnx -c Release`：通过（后端有改动时）。
- [ ] Galaxy 有改动：`galaxy/web` typecheck 与 `galaxy/Galaxy.slnx` build 通过。
- [ ] 改脚本：`node --check` 通过；改 JSON：解析通过。
- [ ] 新增文案在 `zh_cn.json`（尽量 `en_us.json`）；无硬编码用户可见文案。
- [ ] 版本相关改动已全量同步（§3.8 的 grep）。
- [ ] CI 改动同步了 `build.yml` 与 `main.yml`。
- [ ] 未绕过 AI 审核、权限、路径白名单等安全边界。
- [ ] 提交信息：仓库无既定规范（AGENTS §8 待补充）；至少写清「改了什么、为什么、如何验证」。

---

## 8. 已知缺口（改到相关区域时先确认）

与 [AGENTS.md](AGENTS.md) §8 一致，这里只列会影响编辑决策的项：

- 无单元/集成测试，验证只能靠 typecheck/build/手测；**不要编造测试结果**。
- `IS6/ISCC.exe` 缺失 → Windows 安装器流程无法在本检出验证。
- `galaxy/web/dist` → `galaxy/wwwroot` 无自动复制脚本 → Galaxy Web 发布步骤不完整。
- 无 lint/格式化工具 → 不要新增格式化依赖或大范围「格式化提交」，会污染 diff。
- Node 版本本机 22 / CI 24.14.0 → 涉及 Node 新特性时以 CI 版本为准，不要依赖 22 的行为做发布结论。
- 两个 CI workflow 重复 → 任何 CI 改动都要双写或先合并。
