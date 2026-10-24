#!/usr/bin/env node
/**
 * 跨平台重命名后端入口文件：DeEarthX.Web[.exe] -> core[.exe]
 * - Windows: DeEarthX.Web.exe -> core.exe
 * - Linux/macOS: DeEarthX.Web -> core
 */
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const ROOT = path.resolve(__dirname, '..');
const PUBLISH_DIR = path.join(ROOT, 'backend-net', 'publish');

// 按平台确定源/目标文件名
const isWindows = process.platform === 'win32';
const candidates = isWindows
  ? ['DeEarthX.Web.exe']
  : ['DeEarthX.Web', 'DeEarthX.Web.exe']; // 兜底：兼容跨平台 publish 产物
const targetName = isWindows ? 'core.exe' : 'core';

let renamed = false;
for (const srcName of candidates) {
  const src = path.join(PUBLISH_DIR, srcName);
  const dst = path.join(PUBLISH_DIR, targetName);
  if (fs.existsSync(src)) {
    if (fs.existsSync(dst)) fs.rmSync(dst);
    fs.renameSync(src, dst);
    console.log(`已重命名: ${srcName} -> ${targetName}`);
    renamed = true;
    break;
  }
}

if (!renamed) {
  console.error(`错误: 未找到后端入口文件（期望 ${candidates.join(' 或 ')}）`);
  console.error(`目录: ${PUBLISH_DIR}`);
  process.exit(1);
}
