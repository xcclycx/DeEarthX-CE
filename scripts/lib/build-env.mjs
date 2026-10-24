import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
export const ROOT = path.resolve(__dirname, '..', '..');

function isWritable(dir) {
  try {
    fs.accessSync(dir, fs.constants.W_OK);
    return true;
  } catch {
    return false;
  }
}

/**
 * 在只读宿主环境（容器 / 沙箱）下，把 dotnet / cargo / pnpm 的缓存与临时目录
 * 重定向到工作区内的可写位置，避免 EROFS / Read-only file system 导致构建失败。
 * 对普通开发机无副作用（HOME 可写时原样返回 process.env）。
 *
 * @returns {{env: Record<string,string>, redirected: boolean}}
 */
export function prepareWritableEnvironment() {
  const env = { ...process.env };
  const homeCache = path.join(os.homedir(), '.cache');

  if (isWritable(homeCache)) {
    return { env, redirected: false };
  }

  env.XDG_CACHE_HOME = path.join(ROOT, '.cache');
  env.TMPDIR = path.join(ROOT, '.tmp');
  env.XDG_RUNTIME_DIR = path.join(ROOT, '.xdg-runtime');
  env.CARGO_HOME = path.join(ROOT, '.cargo');
  env.DOTNET_CLI_HOME = path.join(ROOT, '.dotnet-cli');
  env.NUGET_PACKAGES = path.join(ROOT, '.nuget');
  env.DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1';
  env.DOTNET_CLI_TELEMETRY_OPTOUT = '1';
  env.DOTNET_NOLOGO = '1';

  for (const dir of [
    env.XDG_CACHE_HOME,
    env.TMPDIR,
    env.XDG_RUNTIME_DIR,
    env.CARGO_HOME,
    env.DOTNET_CLI_HOME,
    env.NUGET_PACKAGES,
  ]) {
    try {
      fs.mkdirSync(dir, { recursive: true });
    } catch {
      /* ignore */
    }
  }

  return { env, redirected: true };
}
