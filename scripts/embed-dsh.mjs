#!/usr/bin/env node
/**
 * 把 DSH（DeepSeek Harness）运行时与独立的 Node 运行时内嵌进安装包资源目录。
 *
 * 产物：
 *   front/src-tauri/resources/dsh/     @deepseek-ai/dsh 及其依赖（取自本机 npm/npx 安装）
 *   front/src-tauri/resources/node/    官方 Node 独立分发（无需用户机器预装 Node）
 *
 * 用法：
 *   node scripts/embed-dsh.mjs                 # 自动探测并内嵌
 *   node scripts/embed-dsh.mjs --force         # 重新复制（忽略已有缓存）
 *   node scripts/embed-dsh.mjs --skip-node     # 只内嵌 DSH，不下载 Node
 *   DEEARTHX_DSH_SOURCE=/path/to/npx/root      # 指定 DSH 分发根目录（含 node_modules）
 *   DEEARTHX_NODE_VERSION=v24.9.0              # 指定 Node 版本
 *
 * 设计说明：
 * - 仅在资源目录缺失或源码更新时才复制，避免每次构建搬 500MB+。
 * - Node 官方 Linux 分发依赖系统 glibc（所有主流发行版自带），不需要用户装 Node 本身。
 * - 内嵌产物已被 .gitignore 排除，不进版本库。
 */
import { execFileSync } from 'node:child_process';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const ROOT = path.resolve(__dirname, '..');

const RESOURCES = path.join(ROOT, 'front', 'src-tauri', 'resources');
const DSH_DEST = path.join(RESOURCES, 'dsh');
const NODE_DEST = path.join(RESOURCES, 'node');
const BUILD_DIR = path.join(ROOT, '.build');
const NODE_CACHE = path.join(BUILD_DIR, 'node');

const args = process.argv.slice(2);
const force = args.includes('--force');
const skipNode = args.includes('--skip-node');
// 「不含运行时」变体：保留 DSH 代码，但**不打包 Node.js**（目标机器需自备 Node）。
const noNode = args.includes('--no-node') || process.env.DEEARTHX_EMBED_NO_NODE === '1';

function log(msg) { console.log(`[embed-dsh] ${msg}`); }
function warn(msg) { console.warn(`[embed-dsh] ! ${msg}`); }
function fail(msg) { console.error(`[embed-dsh] ✗ ${msg}`); process.exit(1); }

function copyDir(src, dest) {
  fs.mkdirSync(dest, { recursive: true });
  for (const entry of fs.readdirSync(src, { withFileTypes: true })) {
    const from = path.join(src, entry.name);
    const to = path.join(dest, entry.name);
    if (entry.isDirectory()) {
      copyDir(from, to);
    } else if (entry.isSymbolicLink()) {
      // 保留软链内容（pnpm/npm 有时用软链）
      try {
        fs.symlinkSync(fs.readlinkSync(from), to);
      } catch {
        fs.copyFileSync(from, to);
      }
    } else if (entry.isFile()) {
      fs.copyFileSync(from, to);
      // 保留可执行位
      try {
        const mode = fs.statSync(from).mode;
        if (mode & 0o111) fs.chmodSync(to, mode);
      } catch { /* ignore */ }
    }
  }
}

// ─────────────────────────────────────────────── DSH 运行时

/** 探测本机已安装的 DSH 分发根目录（含 node_modules/@deepseek-ai/dsh）。 */
function findDshSource() {
  const env = process.env.DEEARTHX_DSH_SOURCE;
  if (env && fs.existsSync(path.join(env, 'node_modules', '@deepseek-ai', 'dsh'))) {
    return env;
  }

  const npxRoot = path.join(os.homedir(), '.npm', '_npx');
  if (fs.existsSync(npxRoot)) {
    const candidates = fs.readdirSync(npxRoot)
      .map((d) => path.join(npxRoot, d))
      .filter((d) => fs.existsSync(path.join(d, 'node_modules', '@deepseek-ai', 'dsh')));
    if (candidates.length) {
      // 取最新修改的那个
      candidates.sort((a, b) => fs.statSync(b).mtimeMs - fs.statSync(a).mtimeMs);
      return candidates[0];
    }
  }

  // 全局 npm 安装
  const globalRoot = path.join(path.dirname(process.execPath), '..', 'lib', 'node_modules');
  if (fs.existsSync(path.join(globalRoot, '@deepseek-ai', 'dsh'))) {
    return path.join(path.dirname(globalRoot));
  }

  return null;
}

function embedDsh() {
  const versionFile = path.join(DSH_DEST, '.embedded-version');
  const source = findDshSource();

  if (!source) {
    warn('未找到本机 DSH 安装（~/.npm/_npx 或 DEEARTHX_DSH_SOURCE）；跳过 DSH 内嵌。');
    warn('安装方式：npx @deepseek-ai/dsh web --help  或  pnpm add -g @deepseek-ai/dsh');
    fs.mkdirSync(DSH_DEST, { recursive: true });
    return false;
  }

  const pkg = JSON.parse(fs.readFileSync(path.join(source, 'node_modules', '@deepseek-ai', 'dsh', 'package.json'), 'utf8'));
  const stamp = `dsh@${pkg.version} from ${source}`;

  if (!force && fs.existsSync(versionFile) && fs.readFileSync(versionFile, 'utf8').trim() === stamp) {
    log(`DSH 已内嵌（${pkg.version}），跳过复制`);
    return true;
  }

  log(`复制 DSH ${pkg.version}：${source} -> ${DSH_DEST}`);
  fs.rmSync(DSH_DEST, { recursive: true, force: true });
  fs.mkdirSync(DSH_DEST, { recursive: true });

  copyDir(path.join(source, 'node_modules'), path.join(DSH_DEST, 'node_modules'));
  if (fs.existsSync(path.join(source, 'package.json'))) {
    fs.copyFileSync(path.join(source, 'package.json'), path.join(DSH_DEST, 'package.json'));
  }
  fs.writeFileSync(versionFile, stamp, 'utf8');

  const size = dirSize(DSH_DEST);
  log(`DSH 内嵌完成：${(size / 1024 / 1024).toFixed(0)} MB`);

  // 直接改造 DSH 本体：删除内置默认模型、接入本软件免费模型、启用语音、关闭 Key 引导。
  // （不用插件/overlay 插点，避免运行时补丁叠加）
  try {
    execFileSync(process.execPath, [path.join(ROOT, 'scripts', 'patch-dsh.mjs')], { stdio: 'inherit' });
  } catch (e) {
    warn(`改造 DSH 本体失败（${e.message}）`);
  }
  return true;
}

// ─────────────────────────────────────────────── 免费模型插件

const PLUGIN_DEST = path.join(RESOURCES, 'dsh-plugins', 'dsh-our-free-model');
const PLUGIN_SRC = path.join(ROOT, '模板', 'dsh-our-free-model');

function embedFreeModelPlugin() {
  if (!fs.existsSync(path.join(PLUGIN_SRC, 'index.js'))) {
    warn('未找到 模板/dsh-our-free-model，跳过免费模型插件内嵌');
    return false;
  }

  const stamp = `our-free-model@${JSON.parse(fs.readFileSync(path.join(PLUGIN_SRC, 'package.json'), 'utf8')).version}`;
  const versionFile = path.join(PLUGIN_DEST, '.embedded-version');
  if (!force && fs.existsSync(versionFile) && fs.readFileSync(versionFile, 'utf8').trim() === stamp) {
    log(`免费模型插件已内嵌（${stamp}），跳过`);
    return true;
  }

  fs.rmSync(PLUGIN_DEST, { recursive: true, force: true });
  fs.mkdirSync(PLUGIN_DEST, { recursive: true });

  // 只复制运行所需文件，排除 node_modules / .git / 测试产物
  const skip = new Set(['node_modules', '.git', 'tsconfig.json', 'package-lock.json']);
  const walk = (src, dest) => {
    for (const entry of fs.readdirSync(src, { withFileTypes: true })) {
      if (skip.has(entry.name)) continue;
      const from = path.join(src, entry.name);
      const to = path.join(dest, entry.name);
      if (entry.isDirectory()) {
        fs.mkdirSync(to, { recursive: true });
        walk(from, to);
      } else if (entry.isFile()) {
        fs.copyFileSync(from, to);
      }
    }
  };
  walk(PLUGIN_SRC, PLUGIN_DEST);
  fs.writeFileSync(versionFile, stamp, 'utf8');
  log(`免费模型插件内嵌完成：${stamp}`);
  return true;
}

// ─────────────────────────────────────────────── Node 运行时

function embedNode() {
  if (noNode || skipNode) {
    // 不含运行时变体：必须确保资源里没有 node 二进制，否则会误打包进去。
    fs.mkdirSync(NODE_DEST, { recursive: true });
    for (const name of ['node', 'node.exe', '.embedded-version']) {
      const target = path.join(NODE_DEST, name);
      if (fs.existsSync(target)) fs.rmSync(target, { force: true });
    }
    warn(noNode
      ? '不包含运行时：未打包 Node.js（目标机器需自行安装 Node，或在设置中指定 node 路径）'
      : '--skip-node：跳过 Node 内嵌（目标机器需自行安装 Node）');
    return false;
  }

  const version = process.env.DEEARTHX_NODE_VERSION ?? 'v24.9.0';
  const platform = process.platform;
  const arch = process.arch;

  if (platform !== 'linux' || arch !== 'x64') {
    warn(`当前平台 ${platform}/${arch} 暂不支持自动内嵌 Node，请手动放入 resources/node/。`);
    fs.mkdirSync(NODE_DEST, { recursive: true });
    return false;
  }

  const nodeBinary = path.join(NODE_DEST, 'node');
  const versionFile = path.join(NODE_DEST, '.embedded-version');
  const stamp = `node@${version}`;

  if (!force && fs.existsSync(nodeBinary) && fs.existsSync(versionFile) && fs.readFileSync(versionFile, 'utf8').trim() === stamp) {
    log(`Node ${version} 已内嵌，跳过`);
    return true;
  }

  fs.mkdirSync(NODE_CACHE, { recursive: true });
  const tarball = path.join(NODE_CACHE, `node-${version}-linux-x64.tar.xz`);
  const extractDir = path.join(NODE_CACHE, `node-${version}-linux-x64`);

  if (!fs.existsSync(tarball)) {
    const url = `https://nodejs.org/dist/${version}/node-${version}-linux-x64.tar.xz`;
    log(`下载 Node ${version}：${url}`);
    try {
      execFileSync('curl', ['-fsSL', '-o', tarball, url], { stdio: 'inherit' });
    } catch (e) {
      warn(`下载 Node 失败（${e.message}）；跳过 Node 内嵌。`);
      fs.mkdirSync(NODE_DEST, { recursive: true });
      return false;
    }
  }

  if (!fs.existsSync(extractDir)) {
    log(`解压 Node ${version}`);
    execFileSync('tar', ['-xJf', tarball, '-C', NODE_CACHE], { stdio: 'inherit' });
  }

  fs.rmSync(NODE_DEST, { recursive: true, force: true });
  fs.mkdirSync(NODE_DEST, { recursive: true });

  // 只带可执行文件：runtime 无需 npm/doc
  const srcBinary = path.join(extractDir, 'bin', 'node');
  if (!fs.existsSync(srcBinary)) fail(`Node 解压结果缺少 bin/node：${srcBinary}`);
  fs.copyFileSync(srcBinary, nodeBinary);
  fs.chmodSync(nodeBinary, 0o755);
  fs.writeFileSync(versionFile, stamp, 'utf8');

  log(`Node 内嵌完成：${(fs.statSync(nodeBinary).size / 1024 / 1024).toFixed(0)} MB`);
  return true;
}

// ─────────────────────────────────────────────── 辅助

function dirSize(dir) {
  let total = 0;
  const walk = (d) => {
    for (const entry of fs.readdirSync(d, { withFileTypes: true })) {
      const full = path.join(d, entry.name);
      try {
        if (entry.isDirectory()) walk(full);
        else if (entry.isFile()) total += fs.statSync(full).size;
      } catch { /* ignore */ }
    }
  };
  walk(dir);
  return total;
}

// ─────────────────────────────────────────────── 主流程

fs.mkdirSync(RESOURCES, { recursive: true });
const dshOk = embedDsh();
const nodeOk = embedNode();
const pluginOk = embedFreeModelPlugin();

// 无论 DSH 是首次复制还是缓存命中，都确保「本体改造」已应用（幂等）。
if (dshOk) {
  try {
    execFileSync(process.execPath, [path.join(ROOT, 'scripts', 'patch-dsh.mjs')], { stdio: 'inherit' });
  } catch (e) {
    warn(`改造 DSH 本体失败：${e.message}`);
  }
}

console.log('');
log('============================================');
log(`DSH 运行时：${dshOk ? '已内嵌' : '未内嵌（缺少安装）'}`);
log(`Node 运行时：${nodeOk ? '已内嵌' : '未内嵌（目标机需自备 Node）'}`);
log(`打包变体：${nodeOk ? '包含运行时（含 Node.js）' : '不包含运行时（不含 Node.js）'}`);
log(`免费模型插件：${pluginOk ? '已内嵌' : '未内嵌'}`);
if (dshOk && nodeOk) {
  const total = dirSize(RESOURCES);
  log(`安装包将额外包含约 ${(total / 1024 / 1024).toFixed(0)} MB 的 AI 运行时`);
}
log('============================================');
