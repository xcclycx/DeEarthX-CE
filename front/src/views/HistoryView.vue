<script lang="ts" setup>
import { computed, onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { message, Modal } from 'ant-design-vue';
import { FolderOpenOutlined, ReloadOutlined, DeleteOutlined, HistoryOutlined } from '@ant-design/icons-vue';
import { get, postJson, request, formatBytes } from '../utils/api';

/**
 * 转换记录（SUG-2）：回看每次制作的来源包、模式、模板、输出目录、
 * 过滤/优化摘要与状态，支持打开目录、删除与清空。
 */
const { t, locale } = useI18n();

interface OptimizationSummary {
  success: boolean;
  memoryMb: number;
  removedClientResources: number;
  sanitizedSensitiveFiles: number;
  generatedScripts: number;
  warnings: string[];
  suggestions: string[];
}

interface ConversionRecord {
  id: string;
  createdAt: string;
  finishedAt?: string | null;
  sourceName: string;
  sourceSizeBytes: number;
  mode: 'server' | 'upload';
  template?: string | null;
  status: 'running' | 'success' | 'failed';
  outputPath?: string | null;
  durationMs: number;
  error?: string | null;
  optimization?: OptimizationSummary | null;
}

const records = ref<ConversionRecord[]>([]);
const loading = ref(false);

const isEmpty = computed(() => !loading.value && records.value.length === 0);

async function load() {
  loading.value = true;
  try {
    const res = await get<{ status: number; data: { total: number; records: ConversionRecord[] } }>('/history');
    records.value = res.data.records ?? [];
  } catch (error: any) {
    message.error(error?.message || t('history.load_failed'));
  } finally {
    loading.value = false;
  }
}

function statusColor(status: ConversionRecord['status']) {
  if (status === 'success') return 'green';
  if (status === 'failed') return 'red';
  return 'blue';
}

function modeText(mode: ConversionRecord['mode']) {
  return mode === 'server' ? t('history.mode_server') : t('history.mode_upload');
}

function formatTime(value?: string | null) {
  if (!value) return '—';
  try {
    return new Date(value).toLocaleString(locale.value);
  } catch {
    return value;
  }
}

function formatDuration(ms: number) {
  if (!ms || ms <= 0) return '—';
  const seconds = Math.round(ms / 1000);
  if (seconds < 60) return `${seconds}s`;
  return `${Math.floor(seconds / 60)}m ${seconds % 60}s`;
}

async function openFolder(record: ConversionRecord) {
  try {
    await get(`/history/${record.id}/folder`);
  } catch (error: any) {
    message.error(error?.message || t('history.open_folder_failed'));
  }
}

function removeRecord(record: ConversionRecord) {
  Modal.confirm({
    title: t('history.delete_title'),
    content: t('history.delete_confirm', { name: record.sourceName }),
    okText: t('common.confirm'),
    cancelText: t('common.cancel'),
    onOk: async () => {
      try {
        await request(`/history/${record.id}`, { method: 'DELETE' });
        records.value = records.value.filter((r) => r.id !== record.id);
        message.success(t('history.deleted'));
      } catch (error: any) {
        message.error(error?.message || t('history.delete_failed'));
      }
    }
  });
}

function clearAll() {
  Modal.confirm({
    title: t('history.clear_title'),
    content: t('history.clear_confirm'),
    okText: t('common.confirm'),
    okType: 'danger',
    cancelText: t('common.cancel'),
    onOk: async () => {
      try {
        await postJson('/history/clear');
        records.value = [];
        message.success(t('history.cleared'));
      } catch (error: any) {
        message.error(error?.message || t('history.clear_failed'));
      }
    }
  });
}

onMounted(load);
</script>

<template>
  <div class="tw:h-full tw:w-full tw:overflow-auto tw:bg-gradient-to-br tw:from-slate-50 tw:via-blue-50 tw:to-indigo-50 tw:p-8">
    <div class="tw:max-w-4xl tw:mx-auto">
      <div class="tw:flex tw:items-start tw:justify-between tw:gap-3 tw:flex-wrap tw:mb-6">
        <div>
          <h1 class="tw:text-3xl tw:font-bold tw:tracking-tight tw:text-gray-800 tw:flex tw:items-center tw:gap-2">
            <HistoryOutlined class="tw:text-emerald-500" />
            {{ t('history.title') }}
          </h1>
          <p class="tw:text-gray-500 tw:mt-1">{{ t('history.subtitle') }}</p>
        </div>
        <div class="tw:flex tw:items-center tw:gap-2">
          <a-button size="small" :loading="loading" @click="load">
            <template #icon><ReloadOutlined /></template>
            {{ t('history.refresh') }}
          </a-button>
          <a-button v-if="records.length" size="small" danger @click="clearAll">
            <template #icon><DeleteOutlined /></template>
            {{ t('history.clear') }}
          </a-button>
        </div>
      </div>

      <a-spin :spinning="loading">
        <a-empty v-if="isEmpty" :description="t('history.empty')" class="tw:mt-16" />

        <div v-else class="tw:flex tw:flex-col tw:gap-3">
          <a-card v-for="record in records" :key="record.id" size="small" class="tw:shadow-sm tw:border tw:border-gray-100">
            <div class="tw:flex tw:items-start tw:justify-between tw:gap-3 tw:flex-wrap">
              <div class="tw:flex-1 tw:min-w-0">
                <div class="tw:flex tw:items-center tw:gap-2 tw:flex-wrap">
                  <span class="tw:font-semibold tw:text-gray-800 tw:truncate">{{ record.sourceName }}</span>
                  <a-tag :color="statusColor(record.status)">
                    {{ t(`history.status_${record.status}`) }}
                  </a-tag>
                  <a-tag>{{ modeText(record.mode) }}</a-tag>
                  <a-tag v-if="record.template">{{ record.template }}</a-tag>
                </div>
                <div class="tw:grid tw:grid-cols-2 md:tw:grid-cols-4 tw:gap-x-4 tw:gap-y-1 tw:mt-2 tw:text-xs tw:text-gray-500">
                  <span>{{ t('history.created') }}: {{ formatTime(record.createdAt) }}</span>
                  <span>{{ t('history.duration') }}: {{ formatDuration(record.durationMs) }}</span>
                  <span>{{ t('history.size') }}: {{ formatBytes(record.sourceSizeBytes) }}</span>
                  <span v-if="record.optimization">
                    {{ t('history.memory') }}: {{ record.optimization.memoryMb }} MB
                  </span>
                </div>
                <div v-if="record.optimization" class="tw:flex tw:gap-3 tw:flex-wrap tw:mt-2 tw:text-xs">
                  <span class="tw:text-emerald-600">{{ t('history.removed_client') }}: {{ record.optimization.removedClientResources }}</span>
                  <span class="tw:text-amber-600">{{ t('history.sanitized') }}: {{ record.optimization.sanitizedSensitiveFiles }}</span>
                  <span class="tw:text-blue-600">{{ t('history.scripts') }}: {{ record.optimization.generatedScripts }}</span>
                  <span v-if="record.optimization.warnings?.length" class="tw:text-orange-600">
                    {{ t('history.warnings') }}: {{ record.optimization.warnings.length }}
                  </span>
                </div>
                <p v-if="record.outputPath" class="tw:text-[11px] tw:text-gray-400 tw:mt-2 tw:break-all">
                  {{ record.outputPath }}
                </p>
                <p v-if="record.error" class="tw:text-[11px] tw:text-red-500 tw:mt-1 tw:break-words">
                  {{ record.error }}
                </p>
              </div>
              <div class="tw:flex tw:items-center tw:gap-2 tw:shrink-0">
                <a-button size="small" :disabled="!record.outputPath" @click="openFolder(record)">
                  <template #icon><FolderOpenOutlined /></template>
                  {{ t('history.open_folder') }}
                </a-button>
                <a-button size="small" danger @click="removeRecord(record)">
                  <template #icon><DeleteOutlined /></template>
                </a-button>
              </div>
            </div>
          </a-card>
        </div>
      </a-spin>
    </div>
  </div>
</template>
