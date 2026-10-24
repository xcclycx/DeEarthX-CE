<script lang="ts" setup>
import { computed, onMounted, ref } from 'vue';
import { useRoute } from 'vue-router';
import { message } from 'ant-design-vue';
import {
    RobotOutlined,
    ThunderboltOutlined,
    CheckOutlined,
    CloseOutlined,
    ReloadOutlined,
    SafetyCertificateOutlined,
} from '@ant-design/icons-vue';
import {
    aiApi,
    type AiConfigView,
    type AiModelOption,
    type AiProposalView,
    type AiPreset,
} from '../utils/aiApi';

const route = useRoute();

const loading = ref(true);
const saving = ref(false);
const loadingModels = ref(false);
const sending = ref(false);

const config = ref<AiConfigView | null>(null);
const models = ref<AiModelOption[]>([]);
const presets = ref<AiPreset[]>([]);
const proposals = ref<AiProposalView[]>([]);
const chatInput = ref('');
const customApiKey = ref('');
const trace = ref<string[]>([]);
const errorContext = ref<string>(String(route.query.error ?? ''));

interface ChatEntry {
    role: 'user' | 'assistant';
    content: string;
    meta?: string;
}

const chatLog = ref<ChatEntry[]>([]);

const pendingProposals = computed(() => proposals.value.filter(p => p.status === 'pending'));
const decidedProposals = computed(() => proposals.value.filter(p => p.status !== 'pending'));

const providerOptions = [
    { value: 'free', label: '默认免费模型（Kilo 免密池，无需 Key）' },
    { value: 'opencode', label: 'OpenCode 免密车道（上游受限时不可用）' },
    { value: 'custom', label: '自定义 OpenAI 兼容 API' },
];

async function loadAll() {
    loading.value = true;
    try {
        config.value = await aiApi.getConfig();
        presets.value = await aiApi.getPresets();
        proposals.value = await aiApi.getProposals();
        if (config.value.enabled) {
            await loadModels();
        }
    } catch (e: any) {
        message.error(`读取 AI 配置失败：${e.message}`);
    } finally {
        loading.value = false;
    }
}

async function loadModels() {
    if (loadingModels.value) return;
    loadingModels.value = true;
    try {
        const data = await aiApi.getModels();
        models.value = data.models ?? [];
    } catch (e: any) {
        message.warning(`获取模型清单失败：${e.message}`);
        models.value = [];
    } finally {
        loadingModels.value = false;
    }
}

async function saveConfig(patch: Partial<AiConfigView> & { apiKey?: string } = {}) {
    if (!config.value) return;
    saving.value = true;
    try {
        // ApiKey 输入框留空表示「保持不变」，由后端沿用旧值。
        config.value = await aiApi.saveConfig({
            enabled: config.value.enabled,
            provider: config.value.provider,
            baseUrl: config.value.baseUrl,
            model: config.value.model,
            autoSuggest: config.value.autoSuggest,
            maxRounds: config.value.maxRounds,
            timeoutSeconds: config.value.timeoutSeconds,
            ...patch,
            apiKey: patch.apiKey ?? (customApiKey.value || undefined),
        });
        customApiKey.value = '';
        message.success('AI 配置已保存');
        if (config.value.enabled) await loadModels();
    } catch (e: any) {
        message.error(`保存失败：${e.message}`);
    } finally {
        saving.value = false;
    }
}

async function toggleEnabled(value: boolean) {
    await saveConfig({ enabled: value });
}

async function onProviderChange(value: 'free' | 'opencode' | 'custom') {
    if (!config.value) return;
    config.value.provider = value;
    // 切换来源后模型清单不同，先清空再按需拉取。
    config.value.model = '';
    await saveConfig({ provider: value, model: '' });
}

async function onPresetChange(id: string) {
    if (!config.value || !id) return;
    const preset = presets.value.find(p => p.id === id);
    if (!preset) return;
    config.value.baseUrl = preset.baseUrl;
    await saveConfig({ baseUrl: preset.baseUrl, model: preset.defaultModel ?? '' });
    if (!preset.needsKey) {
        message.info(`${preset.name} 无需 API Key，直接拉取模型即可`);
    }
}

async function send() {
    const text = chatInput.value.trim();
    if (!text) {
        message.warning('请输入要让 AI 检查的内容');
        return;
    }
    if (!config.value?.enabled) {
        message.warning('请先启用 AI 模式');
        return;
    }

    chatLog.value.push({ role: 'user', content: text });
    chatInput.value = '';
    sending.value = true;

    try {
        const result = await aiApi.chat(text, errorContext.value || undefined);
        chatLog.value.push({
            role: 'assistant',
            content: result.reply,
            meta: `${result.provider} · ${result.model}`,
        });
        trace.value = result.trace ?? [];
        proposals.value = await aiApi.getProposals();
        errorContext.value = ''; // 上下文只用一次
        if (result.proposals?.length) {
            message.info(`已生成 ${result.proposals.length} 条待审核变更，未审核前不会生效`);
        }
    } catch (e: any) {
        message.error(`AI 分析失败：${e.message}`);
        chatLog.value.push({ role: 'assistant', content: `调用失败：${e.message}` });
    } finally {
        sending.value = false;
    }
}

async function approve(item: AiProposalView) {
    try {
        const result = await aiApi.approve(item.id);
        if (result.status === 'failed') {
            message.error(`执行失败：${result.error ?? '未知原因'}`);
        } else {
            message.success(`已应用：${item.title}`);
        }
        proposals.value = await aiApi.getProposals();
    } catch (e: any) {
        message.error(`通过失败：${e.message}`);
    }
}

async function reject(item: AiProposalView) {
    try {
        await aiApi.reject(item.id);
        message.success(`已拒绝：${item.title}（未对磁盘做任何修改）`);
        proposals.value = await aiApi.getProposals();
    } catch (e: any) {
        message.error(`拒绝失败：${e.message}`);
    }
}

function statusColor(status: string) {
    if (status === 'approved') return 'green';
    if (status === 'rejected') return 'default';
    if (status === 'failed') return 'red';
    return 'orange';
}

function statusText(status: string) {
    if (status === 'approved') return '已应用';
    if (status === 'rejected') return '已拒绝';
    if (status === 'failed') return '执行失败';
    return '待审核';
}

function formatBytes(bytes?: number) {
    if (!bytes) return '';
    if (bytes < 1024) return `${bytes} B`;
    if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`;
    return `${(bytes / 1024 / 1024).toFixed(1)} MB`;
}

onMounted(loadAll);
</script>

<template>
    <div class="tw:h-full tw:w-full tw:flex tw:flex-col tw:p-4 md:tw:p-6 tw:overflow-auto">
        <div class="tw:mb-4 md:tw:mb-6">
            <h1 class="tw:text-xl md:tw:text-2xl tw:font-bold tw:mb-2">
                <RobotOutlined /> AI 模式
            </h1>
            <p class="tw:text-gray-500 tw:text-sm md:tw:text-base">
                服务端报错时自动分析原因、提出修改与模组下载方案。
            </p>
        </div>

        <a-spin :spinning="loading">
            <!-- 错误上下文 -->
            <a-alert
                v-if="errorContext"
                type="warning"
                show-icon
                class="tw:mb-4"
                message="正在带着错误上下文分析"
                :description="errorContext.slice(0, 400)"
                closable
                @close="errorContext = ''"
            />

            <!-- 配置 -->
            <a-card class="tw:mb-4" title="模型配置">
                <template #extra>
                    <a-tag :color="config?.enabled ? 'green' : 'default'">
                        {{ config?.enabled ? '已启用' : '未启用' }}
                    </a-tag>
                </template>

                <div class="tw:flex tw:items-center tw:gap-3 tw:mb-4">
                    <span class="tw:font-medium">启用 AI 模式</span>
                    <a-switch
                        :checked="config?.enabled"
                        :loading="saving"
                        checked-children="开"
                        un-checked-children="关"
                        @change="toggleEnabled"
                    />
                    <span class="tw:text-xs tw:text-gray-400">启用后，服务端报错会提示你使用 AI 模式</span>
                </div>

                <a-form layout="vertical">
                    <a-form-item label="模型来源">
                        <a-select
                            :value="config?.provider"
                            :options="providerOptions"
                            style="width: 100%"
                            @change="onProviderChange"
                        />
                    </a-form-item>

                    <template v-if="config?.provider === 'custom'">
                        <a-form-item label="快速预设（可选，选中自动填 Base URL）">
                            <a-select
                                :options="presets.map(p => ({ value: p.id, label: p.needsKey ? p.name : `${p.name} · 免 Key` }))"
                                show-search
                                allow-clear
                                style="width: 100%"
                                placeholder="例如 NVIDIA NIM / OpenRouter / Ollama"
                                @change="(id: string) => onPresetChange(id)"
                            />
                            <div class="tw:text-xs tw:text-gray-400 tw:mt-1">
                                预设来自模板列出的提供商；Ollama、LM Studio 为纯本机、无需 Key。
                            </div>
                        </a-form-item>
                        <a-form-item label="Base URL（OpenAI 兼容，末尾不要带 /chat/completions）">
                            <a-input
                                :value="config?.baseUrl"
                                placeholder="https://api.example.com/v1"
                                @update:value="(v: string) => { if (config) config.baseUrl = v; }"
                            />
                        </a-form-item>
                        <a-form-item label="API Key">
                            <a-input-password
                                v-model:value="customApiKey"
                                placeholder="留空表示保持原来的 Key 不变"
                            />
                            <div v-if="config?.hasApiKey" class="tw:text-xs tw:text-gray-400 tw:mt-1">
                                当前已配置：{{ config.apiKeyHint }}
                            </div>
                        </a-form-item>
                    </template>

                    <a-form-item label="模型">
                        <div class="tw:flex tw:gap-2">
                            <a-select
                                :value="config?.model || config?.effectiveModel"
                                :options="models.map(m => ({ value: m.id, label: m.free ? `${m.name}（免费）` : m.name }))"
                                show-search
                                allow-clear
                                style="flex: 1"
                                placeholder="默认使用该来源的内置免费模型"
                                @change="(v: string) => saveConfig({ model: v ?? '' })"
                            />
                            <a-button :loading="loadingModels" @click="loadModels">
                                <ReloadOutlined /> 刷新
                            </a-button>
                        </div>
                        <div class="tw:text-xs tw:text-gray-400 tw:mt-1">
                            当前生效：{{ config?.effectiveModel }} @ {{ config?.effectiveBaseUrl }}
                        </div>
                    </a-form-item>

                    <a-form-item>
                        <a-space>
                            <a-button type="primary" :loading="saving" @click="saveConfig()">保存配置</a-button>
                            <a-checkbox
                                :checked="config?.autoSuggest"
                                @change="(e: any) => saveConfig({ autoSuggest: !!e.target.checked })"
                            >
                                报错后自动提示使用 AI 模式
                            </a-checkbox>
                        </a-space>
                    </a-form-item>
                </a-form>

                <a-alert
                    type="info"
                    show-icon
                    message="默认免费模型无需登录、无需 API Key，开箱即用；也可切换到自定义 API。（可以感谢dsh-our-free-model的免费模型）"
                />
            </a-card>

            <!-- 对话 -->
            <a-card class="tw:mb-4" title="AI 分析与修改建议">
                <template #extra>
                    <SafetyCertificateOutlined class="tw:text-green-500" />
                    <span class="tw:text-xs tw:text-gray-500 tw:ml-1">变更需人工审核</span>
                </template>

                <div class="tw:max-h-80 tw:overflow-auto tw:mb-3 tw:space-y-2">
                    <div v-if="chatLog.length === 0" class="tw:text-gray-400 tw:text-sm tw:py-6 tw:text-center">
                        描述遇到的问题，例如「服务端启动报错，帮我看看是哪个模组不兼容」
                    </div>
                    <div
                        v-for="(entry, index) in chatLog"
                        :key="index"
                        class="tw:p-3 tw:rounded tw:text-sm"
                        :class="entry.role === 'user' ? 'tw:bg-blue-50' : 'tw:bg-gray-50'"
                    >
                        <div class="tw:font-medium tw:mb-1">
                            {{ entry.role === 'user' ? '我' : 'AI' }}
                            <span v-if="entry.meta" class="tw:text-xs tw:text-gray-400 tw:ml-2">{{ entry.meta }}</span>
                        </div>
                        <div class="tw:whitespace-pre-wrap">{{ entry.content }}</div>
                    </div>
                </div>

                <a-textarea
                    v-model:value="chatInput"
                    :rows="3"
                    placeholder="描述问题，或直接让 AI 检查最近的报错…"
                    :disabled="!config?.enabled"
                    @press-enter="(e: any) => { if (!e.shiftKey) send(); }"
                />
                <div class="tw:mt-2 tw:flex tw:justify-between tw:items-center">
                    <span class="tw:text-xs tw:text-gray-400">
                        提示：AI 只会生成「待审核」变更，不会直接修改任何文件
                    </span>
                    <a-button
                        type="primary"
                        :loading="sending"
                        :disabled="!config?.enabled"
                        @click="send"
                    >
                        <ThunderboltOutlined /> 开始分析
                    </a-button>
                </div>

                <a-collapse v-if="trace.length" class="tw:mt-3" ghost>
                    <a-collapse-panel key="trace" header="执行步骤">
                        <ul class="tw:text-xs tw:text-gray-500 tw:pl-4">
                            <li v-for="(line, i) in trace" :key="i">{{ line }}</li>
                        </ul>
                    </a-collapse-panel>
                </a-collapse>
            </a-card>

            <!-- 审核 -->
            <a-card title="待审核变更">
                <template #extra>
                    <a-tag color="orange">{{ pendingProposals.length }} 条待审核</a-tag>
                </template>

                <a-empty v-if="pendingProposals.length === 0" description="暂无待审核变更" />

                <div v-for="item in pendingProposals" :key="item.id" class="tw:border tw:rounded tw:p-3 tw:mb-3">
                    <div class="tw:flex tw:justify-between tw:items-start tw:gap-3">
                        <div class="tw:flex-1">
                            <div class="tw:font-medium tw:mb-1">
                                <a-tag :color="item.kind === 'mod_download' ? 'blue' : 'purple'">
                                    {{ item.kind === 'mod_download' ? '模组下载' : '文件修改' }}
                                </a-tag>
                                {{ item.title }}
                            </div>
                            <div v-if="item.reason" class="tw:text-sm tw:text-gray-500 tw:mb-2">{{ item.reason }}</div>
                            <div v-if="item.path" class="tw:text-xs tw:text-gray-400 tw:break-all">
                                路径：{{ item.path }}
                            </div>
                            <div v-if="item.url" class="tw:text-xs tw:text-gray-400 tw:break-all">
                                下载：{{ item.url }}
                            </div>
                            <div v-if="item.targetDir" class="tw:text-xs tw:text-gray-400 tw:break-all">
                                目标目录：{{ item.targetDir }}
                            </div>
                            <a-collapse v-if="item.content" ghost class="tw:mt-2">
                                <a-collapse-panel key="content" header="查看将要写入的内容">
                                    <pre class="tw:text-xs tw:bg-gray-50 tw:p-2 tw:rounded tw:max-h-60 tw:overflow-auto tw:whitespace-pre-wrap">{{ item.content }}</pre>
                                </a-collapse-panel>
                            </a-collapse>
                        </div>
                        <a-space direction="vertical">
                            <a-button type="primary" size="small" @click="approve(item)">
                                <CheckOutlined /> 通过并应用
                            </a-button>
                            <a-button danger size="small" @click="reject(item)">
                                <CloseOutlined /> 拒绝
                            </a-button>
                        </a-space>
                    </div>
                </div>

                <a-divider v-if="decidedProposals.length" />
                <div v-if="decidedProposals.length" class="tw:space-y-2">
                    <div class="tw:text-sm tw:text-gray-500 tw:mb-2">历史记录</div>
                    <div
                        v-for="item in decidedProposals"
                        :key="item.id"
                        class="tw:text-xs tw:flex tw:gap-2 tw:items-center tw:text-gray-500"
                    >
                        <a-tag :color="statusColor(item.status)">{{ statusText(item.status) }}</a-tag>
                        <span>{{ item.title }}</span>
                        <span v-if="item.appliedBytes">（{{ formatBytes(item.appliedBytes) }}）</span>
                        <span v-if="item.error" class="tw:text-red-500">{{ item.error }}</span>
                    </div>
                </div>
            </a-card>
        </a-spin>
    </div>
</template>
