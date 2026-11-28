<script lang="ts" setup>
import { computed, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { message } from 'ant-design-vue';
import {
  CheckCircleOutlined,
  CloseCircleOutlined,
  ExclamationCircleOutlined,
  MinusCircleOutlined,
  SafetyCertificateOutlined
} from '@ant-design/icons-vue';
import { get } from '../utils/api';

/**
 * 开服前「环境体检」面板（SUG-1）。
 *
 * 把磁盘/Java/端口/网络/整合包完整性/内存检查集中成一张清单，
 * 区分「阻断」与「提醒」；每个可操作项都展示 Action 建议。
 */
const props = defineProps<{ archivePath?: string }>();
const { t } = useI18n();

interface CheckItem {
  id: string;
  title: string;
  level: 'pass' | 'warn' | 'block' | 'skip';
  detail: string;
  action?: string | null;
}

interface CheckResult {
  status: 'ok' | 'warn' | 'block';
  checkedAt: string;
  pass: number;
  warn: number;
  block: number;
  skip: number;
  checks: CheckItem[];
  summary: string;
}

const checks = ref<CheckItem[]>([]);
const result = ref<CheckResult | null>(null);
const loading = ref(false);

const hasArchive = computed(() => Boolean(props.archivePath));

async function runCheck() {
  loading.value = true;
  try {
    const query = new URLSearchParams();
    if (props.archivePath) query.set('archive', props.archivePath);
    const res = await get<{ status: number; data: CheckResult }>(`/preflight/check?${query.toString()}`, 30000);
    result.value = res.data;
    checks.value = res.data.checks ?? [];
    if (res.data.status === 'ok') {
      message.success(res.data.summary);
    } else if (res.data.status === 'warn') {
      message.warning(res.data.summary);
    } else {
      message.error(res.data.summary);
    }
  } catch (error: any) {
    message.error(error?.message || t('preflight.failed'));
  } finally {
    loading.value = false;
  }
}

function levelIcon(level: CheckItem['level']) {
  if (level === 'pass') return CheckCircleOutlined;
  if (level === 'warn') return ExclamationCircleOutlined;
  if (level === 'block') return CloseCircleOutlined;
  return MinusCircleOutlined;
}

function levelClass(level: CheckItem['level']) {
  if (level === 'pass') return 'tw:text-emerald-600 tw:bg-emerald-50 tw:border-emerald-200';
  if (level === 'warn') return 'tw:text-amber-600 tw:bg-amber-50 tw:border-amber-200';
  if (level === 'block') return 'tw:text-red-600 tw:bg-red-50 tw:border-red-200';
  return 'tw:text-gray-500 tw:bg-gray-50 tw:border-gray-200';
}

function levelText(level: CheckItem['level']) {
  return t(`preflight.level_${level}`);
}
</script>

<template>
  <div class="tw:w-full tw:mt-4 tw:bg-white tw:rounded-xl tw:shadow-sm tw:border tw:border-gray-100 tw:p-4">
    <div class="tw:flex tw:items-center tw:justify-between tw:gap-3 tw:flex-wrap">
      <div class="tw:flex tw:items-center tw:gap-2">
        <span class="tw:w-8 tw:h-8 tw:rounded-lg tw:bg-gradient-to-br tw:from-emerald-500 tw:to-cyan-500 tw:text-white tw:flex tw:items-center tw:justify-center tw:shadow">
          <SafetyCertificateOutlined />
        </span>
        <div>
          <p class="tw:text-sm tw:font-semibold tw:text-gray-800">{{ t('preflight.title') }}</p>
          <p class="tw:text-xs tw:text-gray-500">{{ hasArchive ? t('preflight.subtitle_with_archive') : t('preflight.subtitle') }}</p>
        </div>
      </div>
      <a-button size="small" type="primary" ghost :loading="loading" @click="runCheck">
        {{ loading ? t('preflight.checking') : t('preflight.run') }}
      </a-button>
    </div>

    <div v-if="result" class="tw:mt-3">
      <div class="tw:text-xs tw:mb-2 tw:flex tw:items-center tw:gap-2 tw:flex-wrap">
        <span class="tw:font-medium tw:text-gray-700">{{ result.summary }}</span>
        <span class="tw:text-gray-400">·</span>
        <span class="tw:text-gray-400">{{ t('preflight.checked_at') }} {{ new Date(result.checkedAt).toLocaleTimeString() }}</span>
      </div>
      <div class="tw:flex tw:flex-col tw:gap-2">
        <div
          v-for="item in checks"
          :key="item.id"
          :class="['tw:flex tw:items-start tw:gap-2 tw:rounded-lg tw:border tw:px-3 tw:py-2', levelClass(item.level)]"
        >
          <component :is="levelIcon(item.level)" class="tw:mt-0.5 tw:shrink-0" />
          <div class="tw:flex-1 tw:min-w-0">
            <div class="tw:flex tw:items-center tw:gap-2 tw:flex-wrap">
              <span class="tw:text-xs tw:font-semibold">{{ item.title }}</span>
              <span class="tw:text-[10px] tw:px-1.5 tw:py-0.5 tw:rounded tw:bg-white/70 tw:border">{{ levelText(item.level) }}</span>
            </div>
            <p class="tw:text-xs tw:mt-0.5 tw:break-words">{{ item.detail }}</p>
            <p v-if="item.action" class="tw:text-[11px] tw:mt-1 tw:opacity-80">→ {{ item.action }}</p>
          </div>
        </div>
      </div>
    </div>
  </div>
</template>
