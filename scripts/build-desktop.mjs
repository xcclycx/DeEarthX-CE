#!/usr/bin/env node
/**
 * DeEarthX-CE 跨平台桌面应用构建编排器（替代 package.json 里的串行 && 链）。
 *
 * 流程（按平台分支）：
 *   backend     — dotnet publish（框架相关，产出 DeEarthX.Web[.exe]）
 *   rename      — DeEarthX.Web[.exe] -> core[.exe]
 *   upx         — 可选压缩（Linux/macOS 无 UPX 或架构不匹配时降级跳过）
 *   back2front  — 复制后端文件到 Tauri binaries/（externalBin 侧车 + resources）
 *   tauri       — Tauri 自带打包（Windows 产出 .exe；Linux 产出 deb/AppImage/rpm）
 *   back2target — 复制后端文件到 target/release/（供 Inno Setup / 运行目录）
 *   [Windows] inno       — Inno Setup 安装包
 *   [Windows] build2root — 移动安装包到根目录并 zip
 *
 * 平台差异：
 *   - Linux/macOS：不使用 Inno Setup，直接以 Tauri 自带 bundle 作为分发物。
 *   - UPX 缺失/架构不匹配时仅告警，不中断构建。
 *   - Linux appimage 需要联网下载 linuxdeploy 工具；网络不可用时降级为警告
 *     （deb 包为纯本地打包，不依赖网络）。
 */
import { spawnSync } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { prepareWritableEnvironment } from './lib/build-env.mjs';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const ROOT = path.resolve(__dirname, '..');

const isWindows = process.platform === 'win32';

// 打包变体：
//   默认（--with-node）   = 包含运行时（内置 Node.js）
//   --no-node             = 不包含运行时（不含 Node.js，DSH 代码仍保留）
const noNodeVariant =
  process.argv.includes('--no-node') || process.env.DEEARTHX_PACKAGE_NO_NODE === '1';
const variantSuffix = noNodeVariant ? '-no-runtime' : '';

const { env: buildEnv, redirected } = prepareWritableEnvironment();
if (redirected) {
  // 让后续所有子进程（含 pnpm -> tauri -> cargo）也继承重定向后的环境。
  Object.assign(process.env, buildEnv);
  console.log('[build] 检测到只读宿主缓存目录，已把 dotnet/cargo/pnpm 缓存重定向到工作区');
}

function run(cmd, args, label, opts = {}) {
  console.log(`\n[build] ==== ${label} ====`);
  console.log(`[build] ${cmd} ${args.join(' ')}`);
  const r = spawnSync(cmd, args, {
    cwd: opts.cwd ?? ROOT,
    stdio: 'inherit',
    shell: isWindows,
    env: buildEnv,
  });
  if (r.error) {
    console.error(`[build] ✗ ${label} 无法执行: ${r.error.message}`);
    process.exit(1);
  }
  if (r.status !== 0) {
    console.error(`[build] ✗ ${label} 失败，退出码 ${r.status}`);
    process.exit(r.status ?? 1);
  }
}

function pnpm(script, label) {
  const pnpmBin = process.platform === 'win32' ? 'pnpm.cmd' : 'pnpm';
  run(pnpmBin, ['run', script], label);
}

function node(script, args, label) {
  run(process.execPath, [script, ...args], label);
}

// 1. backend
pnpm('backend', 'dotnet publish 后端');

// 2. rename backend
node(path.join('scripts', 'rename-backend.mjs'), [], '重命名后端入口 core[.exe]');

// 3. upx（可选，容错）
node(path.join('scripts', 'upx.mjs'), [], 'UPX 压缩（可选）');

// 4. backend -> Tauri binaries
node(path.join('b2f.js'), ['b2f'], '复制后端到 Tauri binaries');

// 5. Tauri 打包（Linux 默认只打 deb，appimage 需联网且失败时容错）
buildTauri();

// 6. backend -> target/release
node(path.join('b2f.js'), ['b2t'], '复制后端到 target/release');

// 7-8. 仅 Windows：Inno Setup + 移动到根目录
if (isWindows) {
  pnpm('inno', 'Inno Setup 编译安装包');
  node(path.join('b2f.js'), ['b2r'], '移动安装包到根目录并 zip');
}

// 9. 变体命名：给安装包加上 -no-runtime 后缀，避免两个变体互相覆盖
renameVariantArtifacts();

// 10. 统一汇总所有可分发包到项目根目录（便于查找分发）
node(path.join('scripts', 'collect-artifacts.mjs'), [], '汇总产物到根目录');

console.log('\n[build] ✅ 构建流程完成');

/**
 * 给安装包重命名以区分变体：
 *   包含运行时：DeEarthX-V4_<ver>_amd64.deb
 *   不含运行时：DeEarthX-V4_<ver>_amd64-no-runtime.deb
 */
function renameVariantArtifacts() {
  const bundleDir = path.join(ROOT, 'front', 'src-tauri', 'target', 'release', 'bundle');
  if (!fs.existsSync(bundleDir)) return;

  // 只处理 bundle/<类型>/ 下的最终产物，绝不递归进 deb/AppDir 的解包负载
  // （否则会把 DSH 依赖里的 OpenConsole.exe 之类文件也改名）。
  const exts = ['.deb', '.rpm', '.AppImage', '.msi', '.exe'];
  const subdirs = ['deb', 'rpm', 'appimage', 'msi', 'nsis'];

  for (const sub of subdirs) {
    const dir = path.join(bundleDir, sub);
    if (!fs.existsSync(dir)) continue;

    for (const name of fs.readdirSync(dir)) {
      const full = path.join(dir, name);
      let stat;
      try { stat = fs.statSync(full); } catch { continue; }
      if (!stat.isFile()) continue;
      if (!exts.some((ext) => name.endsWith(ext))) continue;

      if (noNodeVariant) {
        if (name.includes('-no-runtime')) continue;
        const target = full.replace(/(\.[^.]+)$/, `${variantSuffix}$1`);
        fs.renameSync(full, target);
        console.log(`[build] 变体命名: ${name} -> ${path.basename(target)}`);
      }
      // 含运行时变体保留同目录下已有的 -no-runtime 产物，两种变体可并存于项目根目录。
    }
  }
}

/**
 * 确保 Tauri 的 Linux 打包工具就位。
 * 缺失时优先用 GitHub 代理下载（默认 https://v6.gh-proxy.org/，可用 DEEARTHX_GH_PROXY 覆盖）。
 */
function ensureTauriBundlerTools() {
  if (process.platform !== 'linux') return;

  const cacheDir = process.env.XDG_CACHE_HOME
    ? path.join(process.env.XDG_CACHE_HOME, 'tauri')
    : path.join(ROOT, '.cache', 'tauri');
  fs.mkdirSync(cacheDir, { recursive: true });

  const proxy = (process.env.DEEARTHX_GH_PROXY ?? 'https://v6.gh-proxy.org/').replace(/\/?$/, '/');
  const tools = [
    {
      name: 'linuxdeploy-x86_64.AppImage',
      url: 'https://github.com/tauri-apps/binary-releases/releases/download/linuxdeploy/linuxdeploy-x86_64.AppImage',
    },
    {
      name: 'linuxdeploy-plugin-appimage.AppImage',
      url: 'https://github.com/tauri-apps/binary-releases/releases/download/linuxdeploy/linuxdeploy-plugin-appimage.AppImage',
    },
  ];

  for (const tool of tools) {
    const dest = path.join(cacheDir, tool.name);
    if (fs.existsSync(dest)) continue;

    const direct = tool.url;
    const viaProxy = proxy + tool.url;
    let ok = false;
    for (const url of [viaProxy, direct]) {
      try {
        console.log(`[build] 下载打包工具: ${url}`);
        const r = spawnSync('curl', ['-fsSL', '--retry', '2', '-o', dest, url], { stdio: 'inherit', env: buildEnv });
        if (r.status === 0 && fs.existsSync(dest) && fs.statSync(dest).size > 1024 * 1024) {
          try { fs.chmodSync(dest, 0o755); } catch { /* ignore */ }
          ok = true;
          break;
        }
      } catch { /* 尝试下一个地址 */ }
    }
    if (!ok) console.warn(`[build] ! 打包工具下载失败：${tool.name}（AppImage 可能失败，deb 不受影响）`);
  }
}

function buildTauri() {
  // 内嵌 DSH（DeepSeek Harness）与独立 Node 运行时；缺少本机 DSH 安装时跳过并告警。
  if (process.env.DEEARTHX_SKIP_DSH === '1') {
    console.log('[build] DEEARTHX_SKIP_DSH=1，跳过 DSH 内嵌');
  } else {
    const embed = path.join(ROOT, 'scripts', 'embed-dsh.mjs');
    const embedEnv = { ...buildEnv };
    if (noNodeVariant) embedEnv.DEEARTHX_EMBED_NO_NODE = '1';
    const r = spawnSync(process.execPath, [embed], { cwd: ROOT, stdio: 'inherit', env: embedEnv });
    if (r.status !== 0) {
      console.warn('[build] ! DSH 内嵌失败（忽略，将生成不含 AI 运行时的安装包）');
    }
  }

  // 确保 AppImage 打包工具就位（缺失时经 GitHub 代理下载）
  ensureTauriBundlerTools();

  // 清理上次构建的 bundle 产物：Tauri 不会删除旧版本安装包（例如改名/升版本后
  // 会同时残留 DeEarthX-V4_4.0.1-beta.deb 与 beta2.deb），收集器会把旧包一起带到根目录。
  const bundleDir = path.join(ROOT, 'front', 'src-tauri', 'target', 'release', 'bundle');
  try {
    if (fs.existsSync(bundleDir)) {
      fs.rmSync(bundleDir, { recursive: true, force: true });
      console.log('[build] 已清理旧 bundle 产物');
    }
  } catch (e) {
    console.warn(`[build] 清理旧 bundle 失败（忽略）: ${e.message}`);
  }

  if (isWindows) {
    // Windows：完整 Tauri 打包（含 .exe）
    pnpm('tauri', 'Tauri 构建（自带 bundle）');
    return;
  }

  // Linux/macOS：先打本地可完成的 deb（不依赖网络），appimage 作为可选附加。
  const tauriCli = path.join(ROOT, 'front', 'node_modules', '.bin', 'tauri');
  console.log(`\n[build] ==== Tauri 构建（Linux deb） ====`);
  let r = spawnSync(tauriCli, ['build', '--bundles', 'deb'], {
    cwd: path.join(ROOT, 'front'),
    stdio: 'inherit',
    env: buildEnv,
  });
  if (r.status !== 0) {
    console.error(`[build] ✗ Tauri deb 打包失败，退出码 ${r.status}`);
    process.exit(r.status ?? 1);
  }

  // appimage 需要联网下载 linuxdeploy；失败只警告，不中断（deb 已产出）。
  console.log(`\n[build] ==== Tauri 构建（Linux appimage，可选） ====`);
  r = spawnSync(tauriCli, ['build', '--bundles', 'appimage'], {
    cwd: path.join(ROOT, 'front'),
    stdio: 'inherit',
    env: buildEnv,
  });
  if (r.status !== 0) {
    console.warn('[build] ! appimage 打包失败（通常因无法联网下载 linuxdeploy），已跳过。deb 包已成功生成。');
  }
}
