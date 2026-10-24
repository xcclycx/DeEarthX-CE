#!/usr/bin/env node
/**
 * 跨平台 UPX 压缩后端入口文件。
 * - Windows: .build/upx.exe 压缩 core.exe
 * - Linux/macOS: .build/upx 压缩 core
 * UPX 不可用或架构不匹配时降级为警告（UPX 是体积优化，非必需）。
 */
import { execFileSync } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const ROOT = path.resolve(__dirname, '..');

const isWindows = process.platform === 'win32';
const upxName = isWindows ? 'upx.exe' : 'upx';
const upxPath = path.join(ROOT, '.build', upxName);
const exeName = isWindows ? 'core.exe' : 'core';
const target = path.join(ROOT, 'backend-net', 'publish', exeName);

if (!fs.existsSync(upxPath)) {
  console.warn(`[upx] 未找到 ${upxName}，跳过压缩（UPX 为可选优化）`);
  process.exit(0);
}

if (!fs.existsSync(target)) {
  console.warn(`[upx] 未找到目标 ${target}，跳过压缩`);
  process.exit(0);
}

try {
  execFileSync(upxPath, ['--force', target], { stdio: 'inherit' });
  console.log(`[upx] 压缩完成: ${target}`);
} catch (err) {
  // err.error（spawn 失败，如架构不匹配 ENOEXEC）或 err.status（UPX 自身退出码非 0）
  const reason = err?.code || err?.status || err?.message || '未知错误';
  console.warn(`[upx] UPX 压缩失败，跳过（不影响产物）: ${reason}`);
  process.exit(0);
}
