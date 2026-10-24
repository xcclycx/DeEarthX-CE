#!/usr/bin/env node
/**
 * 构建产物收集器：把散落在深层目录里的可分发包全部汇总到项目根目录，便于查找与分发。
 *
 * 收集来源：
 *   - front/src-tauri/target/release/bundle/**   Tauri 自带 bundle（deb / rpm / AppImage / msi / nsis）
 *   - dist/**                                     跨平台后端发行包（zip / tar.gz / sha256 / manifest）
 *
 * 行为：复制（保留原位置，不破坏增量构建缓存），同名覆盖为最新构建。
 * 用法：
 *   node scripts/collect-artifacts.mjs
 *   node scripts/collect-artifacts.mjs --quiet   # 仅复制，不打印清单
 */
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const ROOT = path.resolve(__dirname, '..');

const BUNDLE_DIR = path.join(ROOT, 'front', 'src-tauri', 'target', 'release', 'bundle');
const DIST_DIR = path.join(ROOT, 'dist');

/** 需要收集的产物扩展名（含安装包与归档包）。 */
const ARTIFACT_EXTS = [
  '.deb',
  '.rpm',
  '.AppImage',
  '.msi',
  '.nsis.zip',
  '.tar.gz',
  '.zip',
];

/** 排除：deb/rpm 解包目录里的中间文件，不是最终可分发包。 */
const EXCLUDED_NAMES = new Set(['data.tar.gz', 'control.tar.gz', 'debian-binary']);

function isArtifact(name) {
  if (EXCLUDED_NAMES.has(name)) return false;
  return ARTIFACT_EXTS.some((ext) => name.endsWith(ext));
}

/** 递归收集目录下匹配扩展名的文件。 */
function collectFrom(dir, maxDepth = 6) {
  if (!fs.existsSync(dir)) return [];

  const out = [];
  const walk = (current, depth) => {
    if (depth > maxDepth) return;
    let entries;
    try {
      entries = fs.readdirSync(current, { withFileTypes: true });
    } catch {
      return;
    }
    for (const e of entries) {
      const full = path.join(current, e.name);
      if (e.isDirectory()) {
        walk(full, depth + 1);
      } else if (e.isFile() && isArtifact(e.name)) {
        out.push(full);
      }
    }
  };
  walk(dir, 0);
  return out;
}

function copyToRoot(src) {
  const dest = path.join(ROOT, path.basename(src));
  try {
    // 已存在且大小相同则跳过（幂等）
    if (fs.existsSync(dest) && fs.statSync(dest).size === fs.statSync(src).size) {
      return { copied: false, dest };
    }
    fs.copyFileSync(src, dest);
    return { copied: true, dest };
  } catch (err) {
    console.warn(`[collect] ⚠ 复制失败: ${path.relative(ROOT, src)} -> ${err.message}`);
    return { copied: false, dest, error: err.message };
  }
}

function humanSize(bytes) {
  const units = ['B', 'KB', 'MB', 'GB'];
  let v = bytes;
  let i = 0;
  while (v >= 1024 && i < units.length - 1) {
    v /= 1024;
    i++;
  }
  return `${v.toFixed(1)} ${units[i]}`;
}

// ------------------------------------------------------------------ 主流程

const files = [...collectFrom(BUNDLE_DIR), ...collectFrom(DIST_DIR)];

// 去重（按 basename）
const byName = new Map();
for (const f of files) {
  if (!byName.has(path.basename(f))) byName.set(path.basename(f), f);
}

const results = [];
for (const [, src] of byName) {
  results.push({ src, ...copyToRoot(src) });
}

if (process.argv.includes('--quiet')) {
  process.exit(0);
}

console.log('\n[collect] ============================================');
if (results.length === 0) {
  console.log('[collect] 暂无可收集的构建产物（请先运行构建）');
} else {
  console.log(`[collect] 已汇总 ${results.length} 个产物到项目根目录：`);
  for (const r of results) {
    const name = path.basename(r.src);
    const size = fs.existsSync(r.dest) ? humanSize(fs.statSync(r.dest).size) : '?';
    const mark = r.copied ? '✓ 复制' : '· 已存在';
    console.log(`  ${mark}  ${name}  (${size})`);
  }
}
console.log('[collect] ============================================\n');
