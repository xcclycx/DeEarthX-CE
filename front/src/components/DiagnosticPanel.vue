<script lang="ts" setup>
import { onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { message } from 'ant-design-vue';
import { FileProtectOutlined, FolderOpenOutlined } from '@ant-design/icons-vue';
import { get, postJson, formatBytes } from '../utils/api';

/**
 * 一键「诊断包 + 反馈」（SUG-3）。
 *
 * 生成前先展示将包含的分组与脱敏说明，用户勾选后生成 zip；
 * 包只落在本机 diagnostics/ 目录，不会自动上传。
 */
const { t } = useI18n();

interface Group {
  id: string;
  title: string;
  description: string;
  redacted: boolean;
  sizeHint?: string;
}

interface Preview {
  appDirectory: string;
  outputDirectory: string;
  groups: Group[];
  defaultInclude: string[];
  privacyNotes: string[];
}

interface BundleResult {
  path: string;
  fileName: string;
  sizeBytes: number;
  createdAt: string;
  files: { name: string; bytes: number }[];
  redactions: string[];
}

const preview = ref<Preview | null>(null);
const selected = ref<string[]>([]);
const modalOpen = ref(false);
const loadingPreview = ref(false);
const generating = ref(false);
const result = ref<BundleResult | null>(null);

async function openModal() {
  modalOpen.value = true;
  if (preview.value) return;
  loadingPreview.value = true;
  try {
    const res = await get<{ status: number; data: Preview }>('/diagnostics/preview');
    preview.value = res.data;
    selected.value = [...res.data.defaultInclude];
  } catch (error: any) {
    message.error(error?.message || t('diagnostic.preview_failed'));
  } finally {
    loadingPreview.value = false;
  }
}

async function generate() {
  if (selected.value.length === 0) {
    message.warning(t('diagnostic.select_at_least_one'));
    return;
  }
  generating.value = true;
  try {
    const res = await postJson<{ status: number; data: BundleResult }>('/diagnostics/package', {
      include: selected.value
    }, 120000);
    result.value = res.data;
    message.success(t('diagnostic.generated', { size: formatBytes(res.data.sizeBytes) }));
  } catch (error: any) {
    message.error(error?.message || t('diagnostic.generate_failed'));
  } finally {
    generating.value = false;
  }
}

async function openFolder() {
  try {
    await get('/diagnostics/folder');
  } catch (error: any) {
    message.error(error?.message || t('diagnostic.open_folder_failed'));
  }
}

onMounted(() => {
  // 预热预览，让用户点开时不需要等待接口。
  void get<{ status: number; data: Preview }>('/diagnostics/preview')
    .then((res) => {
      preview.value = res.data;
      selected.value = [...res.data.defaultInclude];
    })
    .catch(() => { /* 后端未就绪时忽略 */ });
});
</script>

<template>
  <div class="tw-bg-white tw:rounded-2xl tw:shadow-lg tw:p-7 tw:mb-6 tw:border tw:border-gray-100">
    <div class="tw:flex tw:items-center tw:justify-between tw:gap-3 tw:flex-wrap">
      <h2 class="tw:text-xl tw:font-bold tw:text-gray-800 tw:flex tw:items-center">
        <span class="tw:w-10 tw:h-10 tw:rounded-xl tw:bg-rose-100 tw:text-rose-600 tw:flex tw:items-center tw:justify-center tw:mr-3 tw:shadow-md">
          <FileProtectOutlined />
        </span>
        {{ t('diagnostic.title') }}
      </h2>
      <a-button type="primary" ghost @click="openModal">
        {{ t('diagnostic.generate_button') }}
      </a-button>
    </div>
    <p class="tw:text-sm tw:text-gray-500 tw:mt-2">{{ t('diagnostic.desc') }}</p>

    <div v-if="result" class="tw:mt-4 tw:p-3 tw:rounded-xl tw:border tw:border-emerald-200 tw:bg-emerald-50/50">
      <p class="tw:text-sm tw:font-semibold tw:text-emerald-700">{{ t('diagnostic.latest') }}</p>
      <p class="tw:text-xs tw:text-gray-600 tw:mt-1 tw:break-all">{{ result.path }}</p>
      <div class="tw:flex tw:items-center tw:gap-3 tw:mt-2 tw:flex-wrap">
        <a-tag color="green">{{ formatBytes(result.sizeBytes) }}</a-tag>
        <a-tag>{{ t('diagnostic.file_count', { count: result.files.length }) }}</a-tag>
        <a-button size="small" @click="openFolder">
          <template #icon><FolderOpenOutlined /></template>
          {{ t('diagnostic.open_folder') }}
        </a-button>
      </div>
    </div>

    <a-modal v-model:open="modalOpen" :title="t('diagnostic.preview_title')" :footer="null" width="680px">
      <a-spin :spinning="loadingPreview">
        <div v-if="preview">
          <a-alert
            type="info"
            show-icon
            :message="t('diagnostic.privacy_title')"
            class="tw:mb-3"
          >
            <template #description>
              <ul class="tw:pl-4 tw:list-disc tw:text-xs tw:space-y-1">
                <li v-for="note in preview.privacyNotes" :key="note">{{ note }}</li>
              </ul>
            </template>
          </a-alert>

          <a-checkbox-group v-model:value="selected" class="tw:w-full">
            <div class="tw:flex tw:flex-col tw:gap-2">
              <label
                v-for="group in preview.groups"
                :key="group.id"
                class="tw:flex tw:items-start tw:gap-2 tw:p-2 tw:rounded-lg tw:border tw:border-gray-100 tw:hover:border-emerald-200 tw:cursor-pointer"
              >
                <a-checkbox :value="group.id" class="tw:mt-0.5" />
                <div class="tw:flex-1">
                  <div class="tw:flex tw:items-center tw:gap-2 tw:flex-wrap">
                    <span class="tw:text-sm tw:font-medium tw:text-gray-800">{{ group.title }}</span>
                    <a-tag v-if="group.redacted" color="orange" class="tw:text-[10px]">{{ t('diagnostic.redacted') }}</a-tag>
                    <span v-if="group.sizeHint" class="tw:text-[10px] tw:text-gray-400">{{ group.sizeHint }}</span>
                  </div>
                  <p class="tw:text-xs tw:text-gray-500 tw:mt-0.5">{{ group.description }}</p>
                </div>
              </label>
            </div>
          </a-checkbox-group>

          <div class="tw:flex tw:justify-end tw:gap-2 tw:mt-4">
            <a-button @click="modalOpen = false">{{ t('common.cancel') }}</a-button>
            <a-button type="primary" :loading="generating" @click="generate">
              {{ t('diagnostic.generate_button') }}
            </a-button>
          </div>
        </div>
      </a-spin>
    </a-modal>
  </div>
</template>
