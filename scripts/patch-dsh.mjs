#!/usr/bin/env node
/**
 * 直接修改内嵌 DSH（DeepSeek Harness）自身的 bundle 配置。
 *
 * 设计原则（按需求）：**不用插件、不用 --patch overlay 插点**，而是改 DSH 自带的
 * `cordis.patch.yml`，让修改成为 DSH 本体的一部分，避免多层补丁叠加导致的不一致。
 *
 * 修改内容：
 *   1. 删除 DSH 内置默认模型（禁用 llm-deepseek / llm-deepseek-account）；
 *   2. 把本软件已有的免费模型直接接入为 DSH 的模型路由（llm-pi-ai / openai-completions，
 *      指向本软件后端的本地 OpenAI 兼容端点，默认模型 kilo-auto/free）；
 *   3. 默认模型改为该路由（agent-default-model）；
 *   4. 关闭「添加一个 API Key 开始使用」引导（ui-settings-models）；
 *   5. 默认启用内置语音输入插件（speech-to-text ×4）。
 *
 * 幂等：重复执行只会替换 `# >>> deearthx >>>` 与 `# <<< deearthx <<<` 之间的块。
 */
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const ROOT = path.resolve(__dirname, '..');
const DSH_ROOT = path.join(ROOT, 'front', 'src-tauri', 'resources', 'dsh', 'node_modules', '@deepseek-ai');

const MARK_START = '    # >>> deearthx 修改块（由 scripts/patch-dsh.mjs 生成，请勿手工编辑）>>>';
const MARK_END = '    # <<< deearthx 修改块 <<<';

const BASE_PATCH = path.join(DSH_ROOT, 'dsh-base', 'cordis.patch.yml');
const WEB_PATCH = path.join(DSH_ROOT, 'dsh-web-app', 'cordis.patch.yml');

function log(msg) { console.log(`[patch-dsh] ${msg}`); }
function fail(msg) { console.error(`[patch-dsh] ✗ ${msg}`); process.exit(1); }

// ── dsh-base：模型层改造（删除内置默认模型 + 直接接入本软件免费模型）

const BASE_BLOCK = `${MARK_START}
    # 1) 删除 DSH 自带的默认模型 provider（DeepSeek 官方 API Key / 账号两条路由）。
    - id: llm-deepseek
      name: '@deepseek-ai/dsh-llm-deepseek-api-key'
      disabled: true

    - id: llm-deepseek-account
      name: '@deepseek-ai/dsh-llm-deepseek-account'
      disabled: true

    # 2) 默认模型改为本软件的免费模型路由（不再依赖任何外部登录或 Key）。
    - id: agent-default-model
      name: '@deepseek-ai/dsh-agent-default-model'
      config:
        provider: deearthx
        model: kilo-auto/free

    # 3) 直接接入本软件已有的免费模型：DSH 通过本软件后端的 OpenAI 兼容端点取模型。
    #    baseURL 端口来自 DeEarthX 启动 DSH 时注入的环境变量，随软件配置变化。
    - id: llm-pi-ai
      name: '@deepseek-ai/dsh-llm-pi-ai'
      config:
        providers:
          deearthx:
            displayName: DeEarthX 免费模型
            api: openai-completions
            baseURL: http://127.0.0.1:37020/ai/v1
            apiKeyEnv: DEARTHX_AI_KEY
            models:
              - id: kilo-auto/free
                name: Kilo Auto（免费）
                contextWindow: 131072
                maxTokens: 8192
              - id: cohere/north-mini-code:free
                name: North Mini Code（免费）
                contextWindow: 131072
                maxTokens: 8192
${MARK_END}
`;

// ── dsh-web-app：界面/引导/语音插件

const WEB_BLOCK = `${MARK_START}
    # 4) 关闭「添加一个 API Key 开始使用」引导：模型已由本软件直接配置。
    - id: ui-settings-models
      name: '@deepseek-ai/dsh-client-ui-settings-models'
      config:
        credentialOnboarding: false

    # 5) 默认启用内置语音输入插件（与 DSH 自带 bundle 条目一致）。
    - id: speech-to-text
      name: '@deepseek-ai/dsh-experimental-speech-to-text'
      config:
        defaultProvider: sensevoice-local

    - id: speech-to-text-sensevoice
      name: '@deepseek-ai/dsh-experimental-speech-to-text-sensevoice'
      config:
        dataRoot: !!js dshHomePath('speech-to-text', 'sensevoice')

    - id: api-speech-to-text
      name: '@deepseek-ai/dsh-experimental-api-speech-to-text'

    - id: ui-voice-input
      name: '@deepseek-ai/dsh-experimental-client-ui-voice-input'
${MARK_END}
`;

/** 把补丁块合并进目标文件（先移除旧块，再追加到文件末尾）。 */
function applyBlock(file, block, label) {
  if (!fs.existsSync(file)) fail(`找不到 ${file}（请先执行 scripts/embed-dsh.mjs 内嵌 DSH）`);

  const original = fs.readFileSync(file, 'utf8');
  let text = original;

  // 移除旧块（含前后可能残留的空行）
  const startIdx = text.indexOf(MARK_START.trimStart());
  if (startIdx >= 0) {
    const endIdx = text.indexOf(MARK_END, startIdx);
    if (endIdx < 0) fail(`${file} 中 deearthx 修改块不完整，请删除后重试`);
    text = text.slice(0, startIdx) + text.slice(endIdx + MARK_END.length);
    text = text.trimEnd() + '\n';
  }

  // 追加到文件末尾（YAML 顶层是 `- insert:` 列表，追加同缩进的列表项）
  if (!text.endsWith('\n')) text += '\n';
  text += block;

  fs.writeFileSync(file, text, 'utf8');
  log(`${label}: ${path.relative(ROOT, file)}（${block.split('\n').length - 2} 行修改）`);
}

// ── 提示词：用本软件 AI 模式的提示词替换 DSH 默认 persona 前缀

const PROMPT_FILE = path.join(ROOT, 'prompts', 'ai-mode.md');
const PRESET_DIR = path.join(DSH_ROOT, 'dsh-web-app', 'presets');

function applyPromptToPresets() {
  if (!fs.existsSync(PROMPT_FILE)) {
    warn(`未找到 ${PROMPT_FILE}，保留 DSH 默认提示词`);
    return;
  }
  if (!fs.existsSync(PRESET_DIR)) {
    warn('未找到 DSH presets 目录，跳过提示词替换');
    return;
  }

  const prompt = fs.readFileSync(PROMPT_FILE, 'utf8').replace(/\r\n/g, '\n').trimEnd();
  // YAML 块标量：相对 prefix 所在缩进再缩进 2 空格
  const blockFor = (indent) => prompt.split('\n').map((line) => (line ? indent + line : '')).join('\n');

  const files = fs.readdirSync(PRESET_DIR).filter((f) => f.endsWith('.patch.yml'));
  let changed = 0;

  for (const name of files) {
    const file = path.join(PRESET_DIR, name);
    const text = fs.readFileSync(file, 'utf8');
    if (!text.includes('- id: persona')) continue;

    // 找到 persona 块内的 prefix: 行（单行标量），替换为块标量
    const replaced = text.replace(
      /^(\s*)prefix:[^\n]*$/m,
      (_m, indent) => `${indent}prefix: |\n${blockFor(indent + '  ')}`,
    );

    if (replaced !== text) {
      fs.writeFileSync(file, replaced, 'utf8');
      changed++;
      log(`提示词: ${path.relative(ROOT, file)}（persona.prefix 已替换为 AI 模式提示词）`);
    }
  }

  if (changed === 0) warn('未在任何预设中找到 persona.prefix，未能替换提示词');
}

// ── 主流程

if (!fs.existsSync(DSH_ROOT)) {
  fail(`未找到内嵌 DSH：${DSH_ROOT}\n请先运行 node scripts/embed-dsh.mjs`);
}

applyBlock(BASE_PATCH, BASE_BLOCK, '模型层');
applyBlock(WEB_PATCH, WEB_BLOCK, '界面层');
applyPromptToPresets();

log('DSH 本体改造完成：已删除内置默认模型、直接接入本软件免费模型、' +
  'AI 模式提示词替换默认提示词、启用语音输入、关闭 API Key 引导');
