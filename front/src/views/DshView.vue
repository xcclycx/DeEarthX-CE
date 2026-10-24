<script lang="ts" setup>
import { computed, onMounted, onUnmounted, ref } from 'vue';
import { useRoute } from 'vue-router';
import { message, Modal } from 'ant-design-vue';
import {
    PlayCircleOutlined,
    PoweroffOutlined,
    ReloadOutlined,
    HistoryOutlined,
    SettingOutlined,
    SafetyCertificateOutlined,
    LinkOutlined,
    FolderOpenOutlined,
    SaveOutlined,
    UndoOutlined,
} from '@ant-design/icons-vue';
import { open } from '@tauri-apps/plugin-dialog';
import {
    dshApi,
    type DshStatus,
    type DshSettingsView,
    type DshHistoryItem,
    type DshPluginItem,
    type DshWorkspaceInfo,
    type DshBackupItem,
} from '../utils/dshApi';

const STATUS_POLL_MS = 5000;

const status = ref<DshStatus | null>(null);
const settings = ref<DshSettingsView | null>(null);
const history = ref<DshHistoryItem[]>([]);
const plugins = ref<DshPluginItem[]>([]);
const pluginsRoot = ref('');
const workspaceInfo = ref<DshWorkspaceInfo | null>(null);
const backups = ref<DshBackupItem[]>([]);
const backupsOpen = ref(false);
const loadingBackups = ref(false);
const backingUp = ref(false);
const route = useRoute();
const errorPrompt = ref('');
const promptModalOpen = ref(false);
const promptAutoSend = ref(false);
const starting = ref(false);
const stopping = ref(false);
const loadingHistory = ref(false);
const settingsOpen = ref(false);
const historyOpen = ref(false);
const historyContent = ref('');
const historyTitle = ref('');
const iframeKey = ref(0);

let timer: ReturnType<typeof setInterval> | null = null;

/** 当前软件主题（用于让 DSH 跟随）。 */
function currentTheme(): 'light' | 'dark' {
    if (document.documentElement.classList.contains('dark')) return 'dark';
    const stored = localStorage.getItem('deearthx_theme') ?? localStorage.getItem('theme');
    return stored === 'dark' ? 'dark' : 'light';
}

/** 把软件主题同步给 DSH（DSH 会热切换）。 */
async function syncTheme() {
    if (!status.value?.running) return;
    try {
        await dshApi.setTheme(currentTheme());
    } catch {
        // 忽略：主题同步失败不影响使用
    }
}

const dshPlugins = computed(() => plugins.value.filter(p => p.usesDsh));
const runtimeLabel = computed(() => {
    const s = status.value;
    if (!s?.runtimeFound) return '未找到 DSH 运行时';
    return s.runtimeSource === '内置' ? '内置 DSH（安装包自带）' : `DSH 运行时（${s.runtimeSource ?? '自动探测'}）`;
});

async function refreshStatus() {
    try {
        status.value = await dshApi.status();
    } catch {
        // 后端未就绪时静默
    }
}

async function loadHistory() {
    loadingHistory.value = true;
    try {
        history.value = await dshApi.history(50);
    } catch (e: any) {
        console.warn('读取 DSH 历史失败:', e.message);
    } finally {
        loadingHistory.value = false;
    }
}

async function loadDetect() {
    try {
        const data = await dshApi.detect();
        plugins.value = data.items;
        pluginsRoot.value = data.pluginsRoot;
    } catch (e: any) {
        console.warn('DSH 插件识别失败:', e.message);
    }
}

async function handleErrorPromptFromRoute() {
    const isPrompt = String(route.query.prompt ?? '') === '1';
    if (!isPrompt) return;

    try {
        const data = await dshApi.getErrorPrompt(String(route.query.error ?? ''), String(route.query.detail ?? ''));
        errorPrompt.value = data.prompt;
        promptAutoSend.value = data.autoSend;
        promptModalOpen.value = true;

        // 先复制到剪贴板：DSH 没有预填输入框的接口，用户粘贴即可发送；
        // 自动发送模式下同样先复制，避免用户漏操作。
        try {
            await navigator.clipboard.writeText(data.prompt);
        } catch {
            // 剪贴板不可用时依赖弹窗里的文本手动复制
        }
    } catch (e: any) {
        message.error(`生成错误提示词失败：${e.message}`);
    }
}

async function copyErrorPrompt() {
    try {
        await navigator.clipboard.writeText(errorPrompt.value);
        message.success('已复制，请在 DSH 输入框中粘贴（Ctrl+V）后发送');
    } catch (e: any) {
        message.warning(`复制失败，请手动选中文本复制：${e.message}`);
    }
}

async function savePromptSettings(autoSend: boolean, includeSystemInfo: boolean) {
    try {
        const result = await dshApi.savePromptSettings(autoSend, includeSystemInfo);
        if (settings.value) {
            settings.value.errorAutoSend = result.autoSend;
            settings.value.errorIncludeSystemInfo = result.includeSystemInfo;
        }
        message.success('已保存报错提示词设置');
    } catch (e: any) {
        message.error(`保存失败：${e.message}`);
    }
}

async function loadWorkspace() {
    try {
        workspaceInfo.value = await dshApi.getWorkspace();
    } catch (e: any) {
        console.warn('读取工作区失败:', e.message);
    }
}

async function loadBackups() {
    loadingBackups.value = true;
    try {
        backups.value = await dshApi.listBackups(100);
    } catch (e: any) {
        message.error(`读取备份失败：${e.message}`);
    } finally {
        loadingBackups.value = false;
    }
}

async function openBackupHistory() {
    backupsOpen.value = true;
    await loadBackups();
}

async function manualBackup() {
    backingUp.value = true;
    try {
        const result = await dshApi.createBackup();
        message.success(
            `备份完成：${result.fileCount} 个文件（新增 ${result.added} / 修改 ${result.modified} / 删除 ${result.deleted}）`,
        );
        await loadBackups();
    } catch (e: any) {
        message.error(`备份失败：${e.message}`);
    } finally {
        backingUp.value = false;
    }
}

async function restoreBackup(item: DshBackupItem) {
    Modal.confirm({
        title: '恢复该备份？',
        content: `将把 ${item.id} 的文件写回工作区：${item.workspace}\n当前未备份的改动可能被覆盖。`,
        okText: '恢复',
        okType: 'danger',
        cancelText: '取消',
        onOk: async () => {
            try {
                const result = await dshApi.restoreBackup(item.id);
                message.success(`已恢复 ${result.restored} 个文件`);
                await loadBackups();
            } catch (e: any) {
                message.error(`恢复失败：${e.message}`);
            }
        },
    });
}

async function pickWorkspace() {
    try {
        const selected = await open({ directory: true, multiple: false, title: '选择 AI 模式工作区' });
        if (typeof selected === 'string' && selected) {
            const result = await dshApi.setWorkspace(selected);
            message.success(`工作区已切换为 ${result.workspace}`);
            if (result.warning) message.warning(result.warning);
            await loadWorkspace();
            await refreshStatus();
            if (result.restarted) {
                iframeKey.value += 1;
                message.success('DSH 已重启，新工作区已生效');
            }
        }
    } catch (e: any) {
        message.error(`设置工作区失败：${e.message}`);
    }
}

function backupTypeLabel(type: string) {
    if (type === 'auto') return { text: '自动', color: 'blue' };
    if (type === 'manual') return { text: '手动', color: 'green' };
    if (type === 'restore') return { text: '恢复', color: 'orange' };
    return { text: type, color: 'default' };
}

function formatBytes(bytes?: number) {
    if (!bytes) return '0 B';
    if (bytes < 1024) return `${bytes} B`;
    if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`;
    return `${(bytes / 1024 / 1024).toFixed(1)} MB`;
}

async function loadSettings() {
    try {
        settings.value = await dshApi.getSettings();
    } catch (e: any) {
        console.warn('读取 DSH 设置失败:', e.message);
    }
}

async function startDsh() {
    starting.value = true;
    try {
        const data = await dshApi.start(currentTheme());
        message.success('DSH 已启动');
        await refreshStatus();
        iframeKey.value += 1;
        void data;
    } catch (e: any) {
        message.error(`启动失败：${e.message}`);
    } finally {
        starting.value = false;
    }
}

async function stopDsh() {
    stopping.value = true;
    try {
        await dshApi.stop();
        message.success('DSH 已停止');
        await refreshStatus();
        await loadHistory();
    } catch (e: any) {
        message.error(`停止失败：${e.message}`);
    } finally {
        stopping.value = false;
    }
}

function reloadFrame() {
    iframeKey.value += 1;
}

function openInBrowser() {
    if (status.value?.url) window.open(status.value.url, '_blank');
}

async function viewHistory(item: DshHistoryItem) {
    try {
        const data = await dshApi.readHistory(item.path);
        historyTitle.value = item.title;
        historyContent.value = data.content;
        historyOpen.value = true;
    } catch (e: any) {
        message.error(`读取失败：${e.message}`);
    }
}

async function pickMigrateDir() {
    try {
        const selected = await open({ directory: true, multiple: false, title: '选择 DSH 数据目录' });
        if (typeof selected === 'string' && selected) {
            await doMigrate(selected);
        }
    } catch (e: any) {
        message.error(`选择目录失败：${e.message}`);
    }
}

async function doMigrate(dir: string) {
    try {
        const result = await dshApi.migrate(dir);
        message.success(result.message);
        await loadSettings();
        await refreshStatus();
    } catch (e: any) {
        message.error(`迁移失败：${e.message}`);
    }
}

async function saveSettings() {
    if (!settings.value) return;
    try {
        await dshApi.saveSettings({
            runtimeEntry: settings.value.runtimeEntry,
            nodePath: settings.value.nodePath,
            port: settings.value.port,
            skipReview: settings.value.skipReview,
        });
        message.success('设置已保存');
        await refreshStatus();
    } catch (e: any) {
        message.error(`保存失败：${e.message}`);
    }
}

/** 关闭人工审核需要二次确认（有安全风险提示）。 */
function onSkipReviewChange(checked: boolean) {
    if (!checked) {
        // 打开审核 = 更安全，直接生效
        if (settings.value) {
            settings.value.skipReview = false;
            void saveSettings();
        }
        return;
    }

    Modal.confirm({
        title: '确认关闭人工审核？',
        okText: '我了解风险，关闭审核',
        okType: 'danger',
        cancelText: '保持开启（推荐）',
        content:
            '关闭后，AI 产生的文件修改、模组下载、新增文件会在生成后立即执行，不再等你逐条确认。\n\n' +
            '这可能误改配置或下载非预期文件，且无法在生效前拦截。请仅在完全信任 AI 行为时关闭。',
        onOk: () => {
            if (settings.value) {
                settings.value.skipReview = true;
                void saveSettings();
            }
        },
    });
}

onMounted(async () => {
    await refreshStatus();
    await loadHistory();
    await loadDetect();
    await loadSettings();
    await loadWorkspace();
    await handleErrorPromptFromRoute();
    timer = setInterval(async () => {
        await refreshStatus();
        await syncTheme();
    }, STATUS_POLL_MS);
});

onUnmounted(() => {
    if (timer) clearInterval(timer);
});
</script>

<template>
    <div class="tw:h-full tw:w-full tw:flex tw:flex-col tw:overflow-hidden">
        <!-- 顶部状态栏 -->
        <div class="tw:flex tw:flex-wrap tw:items-center tw:gap-3 tw:px-4 tw:py-3 tw:border-b tw:bg-white">
            <div class="tw:flex tw:items-center tw:gap-2">
                <span class="tw:font-bold tw:text-lg">AI 模式</span>
                <a-tag :color="status?.running ? 'green' : 'default'">
                    {{ status?.running ? 'DSH 运行中' : '未启动' }}
                </a-tag>
                <a-tag v-if="status?.embedded" color="blue">内置</a-tag>
            </div>

            <div class="tw:text-xs tw:text-gray-500 tw:flex-1 tw:min-w-0 tw:truncate">
                <div class="tw:truncate">工作区：{{ workspaceInfo?.workspace ?? '—' }}</div>
                {{ runtimeLabel }}
                <span v-if="status?.runtimeEntry" class="tw:ml-2 tw:text-gray-400">· {{ status.runtimeEntry }}</span>
            </div>

            <a-space>
                <a-button v-if="!status?.running" type="primary" :loading="starting" @click="startDsh">
                    <PlayCircleOutlined /> 启动
                </a-button>
                <a-button v-else danger :loading="stopping" @click="stopDsh">
                    <PoweroffOutlined /> 停止
                </a-button>
                <a-button v-if="status?.running" @click="reloadFrame"><ReloadOutlined /> 重载</a-button>
                <!-- <a-button v-if="status?.running" @click="openInBrowser"><LinkOutlined /> 浏览器打开</a-button> -->
                <a-button @click="openBackupHistory"><HistoryOutlined /> 备份历史</a-button>
                <a-button :loading="backingUp" @click="manualBackup"><SaveOutlined /> 立即备份</a-button>
                <a-button @click="pickWorkspace"><FolderOpenOutlined /> 工作区</a-button>
                <a-button @click="settingsOpen = true"><SettingOutlined /> 设置</a-button>
            </a-space>
        </div>

        <!-- 使用前必须先启动 -->
        <div v-if="!status?.running" class="tw:flex-1 tw:overflow-auto tw:p-4 md:tw:p-6">
            <a-alert
                type="info"
                show-icon
                class="tw:mb-4"
                message="使用 AI 模式，需要先点击上方的「启动」"
                description="启动后 DSH（DeepSeek Harness）会以本地服务方式嵌入此页面，你在这里发送的所有对话都直接由 DSH 处理。未启动时，这里仍可查看历史记录。"
            />

            <a-alert
                v-if="status && !status.runtimeFound"
                type="warning"
                show-icon
                class="tw:mb-4"
                message="未找到 DSH 运行时"
                description="请安装包含内置 DSH 的版本，或在「设置」中指定 @deepseek-ai/dsh/lib/bin.js 路径。"
            />

            <!-- 插件 DSH 识别 -->
            <a-card class="tw:mb-4" title="插件 DSH 识别" size="small">
                <template #extra>
                    <a-tag :color="dshPlugins.length ? 'purple' : 'default'">
                        {{ dshPlugins.length }} / {{ plugins.length }} 个插件使用 DSH
                    </a-tag>
                </template>

                <a-empty v-if="plugins.length === 0" description="还没有安装插件" />
                <div v-else class="tw:space-y-2">
                    <div
                        v-for="plugin in plugins"
                        :key="plugin.pluginId"
                        class="tw:flex tw:items-start tw:gap-2 tw:text-sm tw:py-1"
                    >
                        <a-tag :color="plugin.usesDsh ? 'purple' : 'default'">
                            {{ plugin.usesDsh ? 'DSH 插件' : '普通插件' }}
                        </a-tag>
                        <div class="tw:flex-1 tw:min-w-0">
                            <div class="tw:font-medium">{{ plugin.pluginId }}</div>
                            <div v-if="plugin.usesDsh" class="tw:text-xs tw:text-gray-400 tw:truncate">
                                依据：{{ plugin.evidence.join('；') }}
                            </div>
                        </div>
                    </div>
                </div>
                <div v-if="pluginsRoot" class="tw:text-xs tw:text-gray-400 tw:mt-2">扫描目录：{{ pluginsRoot }}</div>
            </a-card>

            <!-- 历史记录 -->
            <a-card title="历史记录" size="small">
                <template #extra>
                    <a-button size="big" :loading="loadingHistory" @click="loadHistory">
                        <HistoryOutlined /> 刷新
                    </a-button>
                </template>

                <a-empty v-if="history.length === 0" description="暂无历史会话（启动 DSH 后开始对话即可产生）" />
                <div v-else class="tw:space-y-2">
                    <div
                        v-for="item in history"
                        :key="item.id + item.path"
                        class="tw:border tw:rounded tw:p-2 tw:cursor-pointer hover:tw:bg-gray-50"
                        @click="viewHistory(item)"
                    >
                        <div class="tw:flex tw:justify-between tw:gap-2">
                            <div class="tw:font-medium tw:text-sm tw:truncate">{{ item.title }}</div>
                            <span class="tw:text-xs tw:text-gray-400 tw:shrink-0">
                                {{ item.updatedAt ? new Date(item.updatedAt).toLocaleString() : '' }}
                            </span>
                        </div>
                        <div v-if="item.preview" class="tw:text-xs tw:text-gray-500 tw:truncate">{{ item.preview }}</div>
                    </div>
                </div>
            </a-card>
        </div>

        <!-- 运行中：内嵌 DSH -->
        <div v-else class="tw:flex-1 tw:relative">
            <iframe
                :key="iframeKey"
                :src="status?.url ?? ''"
                class="tw:w-full tw:h-full tw:border-0"
                allow="clipboard-read; clipboard-write"
                referrerpolicy="no-referrer"
            />
        </div>

        <!-- 备份历史 -->
        <a-drawer v-model:open="backupsOpen" title="备份历史" width="640">
            <div class="tw:mb-3 tw:flex tw:items-center tw:justify-between">
                <span class="tw:text-xs tw:text-gray-500">
                    每次打开 AI 模式会自动备份；也可随时手动备份。保留最近 30 条。
                </span>
                <a-space>
                    <a-button size="small" :loading="loadingBackups" @click="loadBackups"><ReloadOutlined /> 刷新</a-button>
                    <a-button size="small" type="primary" :loading="backingUp" @click="manualBackup">
                        <SaveOutlined /> 立即备份
                    </a-button>
                </a-space>
            </div>

            <a-empty v-if="backups.length === 0" description="暂无备份记录" />
            <div v-else class="tw:space-y-3">
                <div v-for="item in backups" :key="item.id" class="tw:border tw:rounded tw:p-3">
                    <div class="tw:flex tw:items-center tw:justify-between tw:gap-2">
                        <div class="tw:flex tw:items-center tw:gap-2">
                            <a-tag :color="backupTypeLabel(item.type).color">{{ backupTypeLabel(item.type).text }}</a-tag>
                            <span class="tw:font-medium tw:text-sm">{{ new Date(item.createdAt).toLocaleString() }}</span>
                        </div>
                        <a-button size="small" @click="restoreBackup(item)"><UndoOutlined /> 恢复</a-button>
                    </div>
                    <div class="tw:text-xs tw:text-gray-500 tw:mt-1 tw:break-all">
                        工作区：{{ item.workspace }} · {{ item.fileCount }} 个文件 · {{ formatBytes(item.totalBytes) }}
                        <span v-if="item.skippedCount"> · 跳过 {{ item.skippedCount }} 项</span>
                    </div>
                    <div class="tw:mt-2 tw:text-xs tw:space-y-1">
                        <div v-if="item.added.length" class="tw:text-green-600">
                            新增 {{ item.added.length }}：{{ item.added.slice(0, 8).join('、') }}<span v-if="item.added.length > 8"> …</span>
                        </div>
                        <div v-if="item.modified.length" class="tw:text-blue-600">
                            修改 {{ item.modified.length }}：{{ item.modified.slice(0, 8).join('、') }}<span v-if="item.modified.length > 8"> …</span>
                        </div>
                        <div v-if="item.deleted.length" class="tw:text-red-600">
                            删除 {{ item.deleted.length }}：{{ item.deleted.slice(0, 8).join('、') }}<span v-if="item.deleted.length > 8"> …</span>
                        </div>
                        <div v-if="item.restored.length" class="tw:text-orange-600">
                            恢复 {{ item.restored.length }}：{{ item.restored.slice(0, 8).join('、') }}<span v-if="item.restored.length > 8"> …</span>
                        </div>
                        <div v-if="!item.added.length && !item.modified.length && !item.deleted.length && !item.restored.length" class="tw:text-gray-400">
                            与上一份备份相比无变化
                        </div>
                    </div>
                </div>
            </div>
        </a-drawer>

        <!-- 设置抽屉 -->
        <a-drawer v-model:open="settingsOpen" title="DSH 设置" width="480">
            <div v-if="settings" class="tw:space-y-4">
                <div>
                    <div class="tw:font-medium tw:mb-1">DSH 数据目录</div>
                    <div class="tw:text-xs tw:text-gray-500 tw:break-all tw:mb-2">{{ settings.home }}</div>
                    <a-button size="small" @click="pickMigrateDir">
                        <FolderOpenOutlined /> 迁移到指定目录
                    </a-button>
                    <div class="tw:text-xs tw:text-gray-400 tw:mt-1">迁移会复制全部会话与配置，原目录保留，确认后可手动删除。</div>
                </div>

                <a-divider />

                <div>
                    <div class="tw:font-medium tw:mb-1">DSH 运行时入口（可选）</div>
                    <a-input
                        v-model:value="settings.runtimeEntry"
                        placeholder="留空自动探测（内置 dsh/ 或 npx 缓存）"
                    />
                    <div class="tw:font-medium tw:mt-3 tw:mb-1">Node 可执行文件（可选）</div>
                    <a-input v-model:value="settings.nodePath" placeholder="留空自动探测（内置 node/ 或 PATH）" />
                    <div class="tw:font-medium tw:mt-3 tw:mb-1">监听端口</div>
                    <a-input-number v-model:value="settings.port" :min="0" :max="65535" style="width: 100%" />
                    <div class="tw:text-xs tw:text-gray-400 tw:mt-1">0 表示由系统自动分配。</div>
                </div>

                <a-divider />

                <div>
                    <div class="tw:flex tw:items-center tw:justify-between">
                        <div>
                            <div class="tw:font-medium">
                                <SafetyCertificateOutlined /> 人工审核
                            </div>
                            <div class="tw:text-xs tw:text-gray-500">
                                开启时，AI 的所有改动必须经你逐条通过才生效（推荐）。
                            </div>
                        </div>
                        <a-switch
                            :checked="!settings.skipReview"
                            checked-children="开启"
                            un-checked-children="关闭"
                            @change="(v: any) => onSkipReviewChange(!v)"
                        />
                    </div>
                    <a-alert
                        v-if="settings.skipReview"
                        type="error"
                        show-icon
                        class="tw:mt-2"
                        message="人工审核已关闭"
                        description="AI 的修改与下载会立即生效，存在误改风险。"
                    />
                </div>

                <a-divider />

                <div>
                    <div class="tw:font-medium tw:mb-1">报错提示词</div>
                    <div class="tw:text-xs tw:text-gray-500 tw:mb-2">
                        服务端报错后跳转 AI 模式时，自动生成「要求 / 错误信息 / 系统信息」提示词。
                    </div>
                    <div class="tw:flex tw:items-center tw:justify-between tw:mb-2">
                        <span class="tw:text-sm">发送方式</span>
                        <a-radio-group
                            :value="settings.errorAutoSend ? 'auto' : 'manual'"
                            size="small"
                            @change="(e: any) => savePromptSettings(e.target.value === 'auto', settings?.errorIncludeSystemInfo ?? true)"
                        >
                            <a-radio-button value="auto">自动发送</a-radio-button>
                            <a-radio-button value="manual">手动发送</a-radio-button>
                        </a-radio-group>
                    </div>
                    <div class="tw:flex tw:items-center tw:justify-between">
                        <span class="tw:text-sm">包含系统信息</span>
                        <a-switch
                            :checked="settings.errorIncludeSystemInfo"
                            @change="(v: any) => savePromptSettings(settings?.errorAutoSend ?? false, !!v)"
                        />
                    </div>
                </div>

                <a-divider />

                <a-button type="primary" block @click="saveSettings">保存设置</a-button>
            </div>
        </a-drawer>

        <!-- 报错提示词 -->
        <a-modal
            v-model:open="promptModalOpen"
            title="已生成错误修复提示词"
            width="720"
            :footer="null"
        >
            <a-alert
                type="info"
                show-icon
                class="tw:mb-3"
                :message="promptAutoSend ? '发送方式：自动发送' : '发送方式：手动发送'"
                :description="promptAutoSend
                    ? '提示词已复制到剪贴板。DSH 暂不支持自动填入输入框，请在 DSH 输入框中粘贴后按回车发送。'
                    : '提示词已复制到剪贴板，请在 DSH 输入框中粘贴（Ctrl+V）后发送。'"
            />
            <pre class="tw:max-h-[50vh] tw:overflow-auto tw:text-xs tw:bg-gray-50 tw:p-3 tw:rounded tw:whitespace-pre-wrap">{{ errorPrompt }}</pre>
            <div class="tw:mt-3 tw:flex tw:justify-end tw:gap-2">
                <a-button @click="promptModalOpen = false">关闭</a-button>
                <a-button type="primary" @click="copyErrorPrompt">复制提示词</a-button>
            </div>
        </a-modal>

        <!-- 历史内容 -->
        <a-modal v-model:open="historyOpen" :title="historyTitle" width="820" :footer="null">
            <pre class="tw:max-h-[60vh] tw:overflow-auto tw:text-xs tw:bg-gray-50 tw:p-3 tw:rounded tw:whitespace-pre-wrap">{{ historyContent }}</pre>
        </a-modal>
    </div>
</template>
