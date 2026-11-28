#!/usr/bin/env node
/**
 * 把 galaxy/web 的前端构建产物同步到 galaxy/wwwroot。
 *
 * 背景（项目收尾测试 P4）：
 *   galaxy/web 的构建输出是 galaxy/web/dist，而 Galaxy 后端从 galaxy/wwwroot 提供静态文件；
 *   仓库此前没有同步脚本，导致 galaxy/wwwroot 长期停留在旧构建，部署出去的 UI 落后于源码。
 *
 * 用法：
 *   node scripts/sync-galaxy-web.mjs
 *   或 pnpm run sync:galaxy-web
 */
import { existsSync, mkdirSync, rmSync, cpSync, readFileSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const scriptDir = dirname(fileURLToPath(import.meta.url));
const repoRoot = resolve(scriptDir, '..');
const distDir = join(repoRoot, 'galaxy', 'web', 'dist');
const wwwrootDir = join(repoRoot, 'galaxy', 'wwwroot');

const distIndex = join(distDir, 'index.html');
if (!existsSync(distIndex)) {
  console.error(`[sync-galaxy-web] 未找到 ${distIndex}`);
  console.error('[sync-galaxy-web] 请先在 galaxy/web 下执行构建：cd galaxy/web && pnpm run build');
  process.exit(1);
}

mkdirSync(wwwrootDir, { recursive: true });

// 指纹命名的 assets 每次构建都不同：先整体清空，避免旧指纹文件残留导致体积膨胀/误引用。
const assetsDir = join(wwwrootDir, 'assets');
if (existsSync(assetsDir)) rmSync(assetsDir, { recursive: true, force: true });

cpSync(join(distDir, 'assets'), join(wwwrootDir, 'assets'), { recursive: true });

// index.html / favicon 等入口文件按 dist 覆盖（保留 wwwroot 内其它自定义静态文件）。
for (const entry of ['index.html', 'favicon.svg', 'favicon.ico', 'robots.txt']) {
  const src = join(distDir, entry);
  if (existsSync(src)) cpSync(src, join(wwwrootDir, entry), { force: true });
}

const fingerprint = (file) => {
  const html = readFileSync(file, 'utf8');
  const match = html.match(/assets\/index-[A-Za-z0-9_-]+\.js/);
  return match ? match[0] : '(未识别到 hash 入口)';
};

console.log(`[sync-galaxy-web] 已同步：${distDir} -> ${wwwrootDir}`);
console.log(`[sync-galaxy-web] dist    index: ${fingerprint(distIndex)}`);
console.log(`[sync-galaxy-web] wwwroot index: ${fingerprint(join(wwwrootDir, 'index.html'))}`);
