#!/usr/bin/env node
/**
 * DeEarthX-CE 跨平台增量构建编排器
 *
 * 提供：
 *   1. 并行构建 4 个发行版本：
 *      - linux-runtime      Linux 运行时版本（framework-dependent）
 *      - linux-standalone   Linux 独立版本（self-contained 单文件）
 *      - windows-runtime    Windows 运行时版本（framework-dependent）
 *      - windows-standalone Windows 独立版本（self-contained 单文件 + UPX）
 *   2. 增量打包：只重新打包「源码有变更」的目标。
 *   3. 构建缓存：记录源码/产物哈希，未变更则不重复 publish/归档。
 *
 * 用法：
 *   node scripts/build.mjs
 *   node scripts/build.mjs --force
 *   node scripts/build.mjs linux-standalone windows-runtime
 *   node scripts/build.mjs --with-tauri          # 同时尝试构建 Linux 桌面包
 *
 * 产物输出到 <项目根>/dist：
 *   DeEarthX-Core-<platform>-<rid>-<variant>.zip / .tar.gz 及 .sha256 校验文件
 *   manifest.json —— 产物清单与哈希
 */

import { spawn } from 'node:child_process';
import { createHash } from 'node:crypto';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { prepareWritableEnvironment } from './lib/build-env.mjs';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const ROOT = path.resolve(__dirname, '..');

// 只读宿主环境下重定向 dotnet/pnpm 缓存，避免 NUGET_PACKAGES 落到只读 HOME。
{
  const { env, redirected } = prepareWritableEnvironment();
  if (redirected) {
    Object.assign(process.env, env);
  }
}

const BACKEND_PROJ = path.join(ROOT, 'backend-net', 'src', 'DeEarthX.Web', 'DeEarthX.Web.csproj');
const CACHE_FILE = path.join(ROOT, '.build-cache.json');
const DIST_DIR = path.join(ROOT, 'dist');

const VERSION = readVersion();
const UPX = findUpx();

/** 构建目标定义 */
const TARGETS = {
  'windows-runtime': {
    platform: 'windows', variant: 'runtime', rid: 'win-x64',
    selfContained: false, publishDir: () => path.join(ROOT, 'backend-net', 'publish', 'win-runtime'),
    artifactExt: '.zip',
  },
  'windows-standalone': {
    platform: 'windows', variant: 'standalone', rid: 'win-x64',
    selfContained: true, publishDir: () => path.join(ROOT, 'backend-net', 'publish', 'win-standalone'),
    artifactExt: '.zip',
  },
  'linux-runtime': {
    platform: 'linux', variant: 'runtime', rid: 'linux-x64',
    selfContained: false, publishDir: () => path.join(ROOT, 'backend-net', 'publish', 'linux-runtime'),
    artifactExt: '.tar.gz',
  },
  'linux-standalone': {
    platform: 'linux', variant: 'standalone', rid: 'linux-x64',
    selfContained: true, publishDir: () => path.join(ROOT, 'backend-net', 'publish', 'linux-standalone'),
    artifactExt: '.tar.gz',
  },
};

// ----------------------------------------------------------------- 日志 / 工具

function log(msg) { console.log(`[build] ${msg}`); }
function warn(msg) { console.warn(`[build] ! ${msg}`); }
function fail(msg) { console.error(`[build] ✗ ${msg}`); process.exit(1); }

function readVersion() {
  try {
    return JSON.parse(fs.readFileSync(path.join(ROOT, 'package.json'), 'utf8')).version ?? '0.0.0';
  } catch { return '0.0.0'; }
}

function findUpx() {
  const candidates = process.platform === 'win32'
    ? [path.join(ROOT, '.build', 'upx.exe')]
    : [path.join(ROOT, '.build', 'upx')];
  for (const c of candidates) if (fs.existsSync(c)) return c;
  return null;
}

function sha256(buf) { return createHash('sha256').update(buf).digest('hex'); }
function hashFile(p) { return sha256(fs.readFileSync(p)); }

function run(command, args, opts = {}) {
  return new Promise((resolve, reject) => {
    if (opts.label) log(`${opts.label}`);
    const child = spawn(command, args, {
      cwd: opts.cwd ?? ROOT,
      stdio: 'inherit',
      shell: process.platform === 'win32',
      env: { ...process.env, ...opts.env },
    });
    child.on('error', reject);
    child.on('close', (code) => (code === 0 ? resolve() : reject(new Error(`${command} 退出码 ${code}`))));
  });
}

/** 递归收集目录内全部文件的相对路径（/ 分隔，字典序）。 */
function listFilesRel(dir) {
  if (!fs.existsSync(dir)) return [];
  const out = [];
  const walk = (d) => {
    for (const e of fs.readdirSync(d, { withFileTypes: true })) {
      const full = path.join(d, e.name);
      if (e.isDirectory()) walk(full);
      else if (e.isFile()) out.push(path.relative(dir, full).split(path.sep).join('/'));
    }
  };
  walk(dir);
  return out.sort();
}

/** 递归收集指定扩展名的文件（/ 分隔）。 */
function listFilesByExt(base, exts) {
  const out = [];
  const skipTop = new Set(['bin', 'obj', 'publish', 'target', 'node_modules', 'dist', '.git']);
  const walk = (d) => {
    let entries;
    try { entries = fs.readdirSync(d, { withFileTypes: true }); } catch { return; }
    for (const e of entries) {
      const full = path.join(d, e.name);
      if (e.isDirectory()) {
        if (!skipTop.has(e.name)) walk(full);
      } else if (exts.some((x) => full.endsWith(x))) {
        out.push(path.relative(base, full).split(path.sep).join('/'));
      }
    }
  };
  walk(base);
  return out.sort();
}

/** 目录内容指纹（可选忽略顶层名字）。 */
function contentFingerprint(dir, ignoreTop = []) {
  const ignore = new Set(ignoreTop);
  const h = createHash('sha256');
  for (const rel of listFilesRel(dir)) {
    if (ignore.has(rel.split('/')[0])) continue;
    h.update(rel).update('\0');
    h.update(hashFile(path.join(dir, ...rel.split('/')))).update('\0');
  }
  return h.digest('hex');
}

/** 后端源码指纹：csproj / .slnx / .props / .cs，全部计入。 */
function backendFingerprint() {
  const h = createHash('sha256');
  h.update(VERSION).update('\0');
  const files = listFilesByExt(path.join(ROOT, 'backend-net'), ['.csproj', '.slnx', '.props', '.cs']);
  for (const rel of files) {
    h.update(rel).update('\0').update(hashFile(path.join(ROOT, 'backend-net', rel))).update('\0');
  }
  return h.digest('hex');
}

function loadCache() {
  try { return JSON.parse(fs.readFileSync(CACHE_FILE, 'utf8')); } catch { return {}; }
}
function saveCache(cache) {
  fs.mkdirSync(path.dirname(CACHE_FILE), { recursive: true });
  fs.writeFileSync(CACHE_FILE, JSON.stringify(cache, null, 2), 'utf8');
}

// ----------------------------------------------------------------- 归档

function tarGz(srcDir, dest) {
  return new Promise((resolve, reject) => {
    log(`打包 tar.gz: ${path.relative(ROOT, srcDir)} -> ${path.relative(ROOT, dest)}`);
    // 增量归档必须先生成干净包：tar/zip 对已存在目标可能做追加/更新，
    // 导致旧文件（例如改名前的 DeEarthX.Web）残留在新包里。
    fs.rmSync(dest, { force: true });
    const child = spawn('tar', ['-czf', dest, '-C', srcDir, '.'], {
      cwd: ROOT, stdio: 'inherit', shell: process.platform === 'win32',
    });
    child.on('error', (e) => reject(new Error(`打包 tar.gz 失败: ${e.message}（需要系统 tar 命令）`)));
    child.on('close', (code) => (code === 0 ? resolve() : reject(new Error(`tar 退出码 ${code}`))));
  });
}

function zipDir(srcDir, dest) {
  return new Promise((resolve, reject) => {
    log(`打包 zip: ${path.relative(ROOT, srcDir)} -> ${path.relative(ROOT, dest)}`);
    // 同 tarGz：先生成干净包，避免 `zip -qr` 更新模式残留旧文件。
    fs.rmSync(dest, { force: true });
    if (process.platform === 'win32') {
      const ps = `$ErrorActionPreference='Stop'; if (Test-Path '${dest}') { Remove-Item '${dest}' -Force }; Compress-Archive -Path '${path.join(srcDir, '*')}' -DestinationPath '${dest}' -Force`;
      const child = spawn('powershell', ['-NoProfile', '-Command', ps], { cwd: ROOT, stdio: 'inherit' });
      child.on('error', (e) => reject(new Error(`powershell 调用失败: ${e.message}`)));
      child.on('close', (code) => (code === 0 ? resolve() : reject(new Error(`powershell 退出码 ${code}`))));
    } else {
      const child = spawn('zip', ['-qr', dest, '.'], { cwd: srcDir, stdio: 'inherit' });
      child.on('error', () => reject(new Error('打包 zip 失败：未找到 zip 工具；Linux 请安装 `zip`，或改用 .tar.gz')));
      child.on('close', (code) => (code === 0 ? resolve() : reject(new Error(`zip 退出码 ${code}`))));
    }
  });
}

// ----------------------------------------------------------------- 构建步骤

async function publishBackend(target, fingerprint, force, cache) {
  const t = TARGETS[target];
  const dir = t.publishDir();
  const key = `publish:${target}`;

  if (!force && cache[key]?.sourceFingerprint === fingerprint && fs.existsSync(dir)) {
    log(`✓ ${target}: 后端源码未变更，跳过 dotnet publish`);
    return dir;
  }

  const args = [
    'publish', BACKEND_PROJ, '-c', 'Release', '-r', t.rid,
    '--self-contained', t.selfContained ? 'true' : 'false',
    `-p:PublishSingleFile=${t.selfContained}`,
    '-p:IncludeNativeLibrariesForSelfExtract=true',
    '-p:DebugType=None', '-p:DebugSymbols=false',
    // 并行发布不同 RID：用 --artifacts-path 把每个目标的中间/还原/输出工件
    // 隔离到独立目录树，避免 4 个 publish 进程争抢共享 obj/ 造成重复 AssemblyInfo
    // 或 project.assets.json 竞争。
    '--artifacts-path', path.join(ROOT, 'backend-net', 'artifacts', target),
    '-o', dir,
  ];
  await run('dotnet', args, { label: `dotnet publish (${target})` });

  cache[key] = { sourceFingerprint: fingerprint, builtAt: new Date().toISOString() };
  return dir;
}

/**
 * 把 dotnet publish 产出的入口统一重命名为 core[.exe]，
 * 与桌面版（build-desktop.mjs）保持一致，避免不同发行版入口名混乱。
 */
function normalizeEntryName(dir, target) {
  const t = TARGETS[target];
  const exeName = t.rid.startsWith('win') ? 'core.exe' : 'core';
  const candidates = t.rid.startsWith('win')
    ? ['DeEarthX.Web.exe', 'DeEarthX.Web', 'core.exe']
    : ['DeEarthX.Web', 'DeEarthX.Web.exe', 'core'];

  const targetPath = path.join(dir, exeName);
  for (const name of candidates) {
    const src = path.join(dir, name);
    if (fs.existsSync(src) && src !== targetPath) {
      if (fs.existsSync(targetPath)) fs.rmSync(targetPath);
      fs.renameSync(src, targetPath);
      return;
    }
  }
}

function findMainExecutable(dir) {
  for (const name of ['core.exe', 'core', 'DeEarthX.Web.exe', 'DeEarthX.Web']) {
    const p = path.join(dir, name);
    if (fs.existsSync(p)) return p;
  }
  let best = null, bestSize = -1;
  for (const rel of listFilesRel(dir)) {
    const full = path.join(dir, ...rel.split('/'));
    const st = fs.statSync(full);
    if (st.size > bestSize) { bestSize = st.size; best = full; }
  }
  return best;
}

async function applyUpx(dir, target) {
  const t = TARGETS[target];
  if (!t.selfContained) return;

  // .NET 的 Windows 单文件发布会内置程序集压缩，UPX 几乎无法再压缩（实测仅 5%），
  // 反而会破坏 zip 的可压缩性（45MB -> 85MB）。因此 Windows 单文件跳过 UPX。
  if (t.rid.startsWith('win')) {
    log(`${target}: Windows 单文件已内置压缩，跳过 UPX`);
    return;
  }

  if (!UPX) { warn(`${target}: 未找到 UPX，跳过压缩`); return; }
  const exe = findMainExecutable(dir);
  if (!exe) { warn(`${target}: 未找到可执行文件，跳过 UPX`); return; }
  await new Promise((resolve) => {
    log(`UPX 压缩 (${target})`);
    const child = spawn(UPX, ['--force', exe], { stdio: 'inherit', shell: process.platform === 'win32' });
    child.on('error', () => { warn('UPX 运行失败，已忽略'); resolve(); });
    child.on('close', () => resolve());
  });
}

async function makeArtifact(target, publishDir, force, cache) {
  const t = TARGETS[target];
  fs.mkdirSync(DIST_DIR, { recursive: true });
  const name = `DeEarthX-Core-${t.platform}-${t.rid}-${t.variant}${t.artifactExt}`;
  const dest = path.join(DIST_DIR, name);
  const key = `artifact:${target}`;
  const dirFp = contentFingerprint(publishDir, ['pdb']);

  if (!force && cache[key]?.contentFingerprint === dirFp && fs.existsSync(dest)) {
    log(`✓ ${target}: 产物未变更，跳过归档`);
    return { target, name, dest, sha256: cache[key].sha256 };
  }

  if (t.artifactExt === '.tar.gz') await tarGz(publishDir, dest);
  else await zipDir(publishDir, dest);

  const fileSha = hashFile(dest);
  fs.writeFileSync(`${dest}.sha256`, `${fileSha}  ${name}\n`, 'utf8');
  cache[key] = { contentFingerprint: dirFp, sha256: fileSha, builtAt: new Date().toISOString() };
  log(`✓ ${target}: 生成 ${name} (${fs.statSync(dest).size} 字节)`);
  return { target, name, dest, sha256: fileSha };
}

async function buildTauriLinux(force, cache) {
  const frontRoot = path.join(ROOT, 'front');
  const fp = contentFingerprint(path.join(frontRoot, 'src'));
  if (!force && cache['tauri:linux']?.sourceFingerprint === fp) {
    log('✓ Tauri Linux: 前端源码未变更，跳过');
    return;
  }
  log('构建 Tauri Linux 桌面包（依赖本机 Tauri/Linux 系统库）...');
  try {
    await run('bash', ['-lc', 'pnpm install && pnpm run tauri build'], { cwd: frontRoot });
    cache['tauri:linux'] = { sourceFingerprint: fp, builtAt: new Date().toISOString() };
  } catch (e) {
    warn(`Tauri Linux 构建失败（可能缺少系统依赖）: ${e.message}`);
  }
}

// ----------------------------------------------------------------- 主流程

async function main() {
  const args = process.argv.slice(2);
  const force = args.includes('--force');
  const withTauri = args.includes('--with-tauri');
  const requested = args.filter((a) => !a.startsWith('--'));

  const unknown = requested.filter((t) => !TARGETS[t]);
  if (unknown.length) fail(`未知目标: ${unknown.join(', ')}（可用: ${Object.keys(TARGETS).join(', ')}）`);
  const targets = requested.length ? requested : Object.keys(TARGETS);

  log(`DeEarthX-CE 增量构建 · 版本 ${VERSION} · 主机 ${os.platform()}/${os.arch()}`);
  log(`目标: ${targets.join(', ')}${force ? ' （--force 强制重建）' : ''}`);
  if (process.platform !== 'linux' && !process.platform.startsWith('win')) {
    warn(`当前主机 ${process.platform} 上 Linux 目标的 -r linux-x64 publish 依赖 .NET 的 RID 支持；跨平台 publish 通常仍可产出 Linux 二进制`);
  }

  // 前置检查：确保必需工具可用（给出友好提示而非裸 ENOENT）。
  {
    const needDotnet = targets.length > 0;
    if (needDotnet) {
      if (process.platform === 'win32') {
        // Windows 上用 where 探测
        await new Promise((resolve) => {
          spawn('where', ['dotnet'], { stdio: 'ignore' }).on('close', (c) => c === 0 ? resolve() : fail('未找到 dotnet，请先安装 .NET SDK 10.0+'));
        });
      } else {
        await new Promise((resolve) => {
          spawn('sh', ['-c', 'command -v dotnet'], { stdio: 'ignore' }).on('close', (c) => c === 0 ? resolve() : fail('未找到 dotnet，请先安装 .NET SDK 10.0+'));
        });
      }
    }
  }

  fs.mkdirSync(DIST_DIR, { recursive: true });
  const fingerprint = backendFingerprint();
  const cache = loadCache(); // 整体只读一次，结束时一次性落盘，避免并行写竞争
  log(`后端源码指纹: ${fingerprint.slice(0, 16)}`);

  // 四个目标并行构建（不同 RID / SelfContained 的 publish 输出目录相互独立，互不阻塞）
  const results = await Promise.all(
    targets.map(async (target) => {
      const publishDir = await publishBackend(target, fingerprint, force, cache);
      normalizeEntryName(publishDir, target);   // DeEarthX.Web -> core（与桌面版统一）
      await applyUpx(publishDir, target);
      return makeArtifact(target, publishDir, force, cache);
    }),
  );

  if (withTauri && targets.some((t) => TARGETS[t].platform === 'linux')) {
    await buildTauriLinux(force, cache);
  }

  saveCache(cache); // 统一落盘缓存

  const manifest = {
    version: VERSION,
    builtAt: new Date().toISOString(),
    host: `${os.platform()}/${os.arch()}`,
    artifacts: results.map((r) => ({
      target: r.target, name: r.name, sha256: r.sha256, path: path.relative(ROOT, r.dest),
    })),
  };
  fs.writeFileSync(path.join(DIST_DIR, 'manifest.json'), JSON.stringify(manifest, null, 2), 'utf8');

  // 把所有可分发包汇总到项目根目录，便于查找与分发。
  await run(process.execPath, [path.join(ROOT, 'scripts', 'collect-artifacts.mjs')], { label: '汇总产物到根目录' });

  log('');
  log('============================================');
  log(`构建完成，共 ${results.length} 个产物：`);
  for (const r of results) log(`  - ${r.name}  sha256:${r.sha256.slice(0, 12)}…`);
  log(`输出目录: ${path.relative(ROOT, DIST_DIR)}（已同步汇总到项目根目录）`);
}

main().catch((e) => { console.error(e); process.exit(1); });