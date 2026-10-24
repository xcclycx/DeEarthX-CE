/**
 * DSH（DeepSeek Harness）内嵌集成 API。
 *
 * 后端接口：
 *   GET  /dsh/status          运行时探测 + 进程状态 + 访问地址
 *   POST /dsh/start           启动内嵌 DSH（返回带 token 的地址）
 *   POST /dsh/stop            停止
 *   GET  /dsh/history         DSH 未运行时也能读的历史会话
 *   GET  /dsh/history/read    读取某个会话原文
 *   GET  /dsh/detect          扫描插件是否使用 DSH
 *   GET  /dsh/settings        设置
 *   PUT  /dsh/settings        保存（运行时路径 / 审核开关）
 *   POST /dsh/migrate         迁移 DSH 数据目录
 */

const API_BASE = `http://localhost:${import.meta.env.VITE_API_PORT || '37019'}`;

async function request<T>(path: string, init?: RequestInit, timeoutMs = 180_000): Promise<T> {
    const response = await fetch(`${API_BASE}${path}`, {
        ...init,
        headers: { 'Content-Type': 'application/json', ...(init?.headers ?? {}) },
        signal: AbortSignal.timeout(timeoutMs),
    });

    const text = await response.text();
    let payload: any = null;
    try {
        payload = text ? JSON.parse(text) : null;
    } catch {
        throw new Error(`响应不是 JSON: ${text.slice(0, 200)}`);
    }

    if (!response.ok || (payload && payload.status >= 400)) {
        throw new Error(payload?.message ?? `HTTP ${response.status}`);
    }

    return payload as T;
}

export interface DshStatus {
    running: boolean;
    url: string | null;
    pid: number | null;
    startedAt: string | null;
    home: string;
    runtimeFound: boolean;
    runtimeEntry: string | null;
    nodePath: string | null;
    runtimeSource: string | null;
    embedded: boolean;
    skipReview: boolean;
    logTail: string;
}

export interface DshSettingsView {
    home: string;
    runtimeEntry: string;
    nodePath: string;
    port: number;
    skipReview: boolean;
    errorAutoSend?: boolean;
    errorIncludeSystemInfo?: boolean;
}

export interface DshHistoryItem {
    id: string;
    title: string;
    updatedAt: string | null;
    source: 'storage' | 'transcript';
    path: string;
    preview: string | null;
}

export interface DshWorkspaceInfo {
    workspace: string;
    configured: string;
    candidates: string[];
    lastBackupId: string | null;
}

export interface DshBackupItem {
    id: string;
    type: 'auto' | 'manual' | 'restore';
    createdAt: string;
    workspace: string;
    fileCount: number;
    totalBytes: number;
    skippedCount: number;
    note?: string;
    added: string[];
    modified: string[];
    deleted: string[];
    restored: string[];
}

export interface DshPluginItem {
    pluginId: string;
    path: string;
    usesDsh: boolean;
    evidence: string[];
}

export const dshApi = {
    status: () => request<{ status: number; data: DshStatus }>('/dsh/status').then(r => r.data),

    start: (theme?: string) =>
        request<{ status: number; data: { url: string; message: string } }>('/dsh/start', {
            method: 'POST',
            body: JSON.stringify({ theme }),
        }).then(r => r.data),

    setTheme: (value: string) =>
        request<{ status: number; data: { value: string } }>('/dsh/theme', {
            method: 'POST',
            body: JSON.stringify({ value }),
        }).then(r => r.data),

    stop: () => request<{ status: number; message: string }>('/dsh/stop', { method: 'POST' }),

    history: (limit = 50) =>
        request<{ status: number; data: DshHistoryItem[] }>(`/dsh/history?limit=${limit}`).then(r => r.data),

    readHistory: (path: string) =>
        request<{ status: number; data: { path: string; content: string } }>(
            `/dsh/history/read?path=${encodeURIComponent(path)}`,
        ).then(r => r.data),

    getErrorPrompt: (message: string, detail?: string) =>
        request<{ status: number; data: { prompt: string; autoSend: boolean; includeSystemInfo: boolean } }>(
            `/dsh/error-prompt?message=${encodeURIComponent(message)}${detail ? `&detail=${encodeURIComponent(detail)}` : ''}`,
        ).then(r => r.data),

    savePromptSettings: (autoSend: boolean, includeSystemInfo: boolean) =>
        request<{ status: number; data: { autoSend: boolean; includeSystemInfo: boolean } }>('/dsh/prompt-settings', {
            method: 'PUT',
            body: JSON.stringify({ autoSend, includeSystemInfo }),
        }).then(r => r.data),

    getWorkspace: () =>
        request<{ status: number; data: DshWorkspaceInfo }>('/dsh/workspace').then(r => r.data),

    setWorkspace: (dir: string) =>
        request<{ status: number; data: { workspace: string; restarted?: boolean; url?: string | null; warning?: string } }>(
            '/dsh/workspace',
            { method: 'PUT', body: JSON.stringify({ dir }) },
        ).then(r => r.data),

    listBackups: (limit = 100) =>
        request<{ status: number; data: DshBackupItem[] }>(`/dsh/backups?limit=${limit}`).then(r => r.data),

    createBackup: () =>
        request<{
            status: number;
            data: { id: string; type: string; workspace: string; fileCount: number; added: number; modified: number; deleted: number };
        }>('/dsh/backups', { method: 'POST' }).then(r => r.data),

    restoreBackup: (id: string) =>
        request<{ status: number; data: { id: string; restored: number; workspace: string } }>(
            `/dsh/backups/${id}/restore`,
            { method: 'POST' },
        ).then(r => r.data),

    detect: () =>
        request<{
            status: number;
            data: { pluginsRoot: string; total: number; dshPlugins: number; items: DshPluginItem[] };
        }>('/dsh/detect').then(r => r.data),

    getSettings: () => request<{ status: number; data: DshSettingsView }>('/dsh/settings').then(r => r.data),

    saveSettings: (settings: Partial<DshSettingsView>) =>
        request<{ status: number; message: string }>('/dsh/settings', {
            method: 'PUT',
            body: JSON.stringify(settings),
        }),

    migrate: (dir: string) =>
        request<{
            status: number;
            data: { migrated: boolean; home: string; previousHome?: string; files?: number; message: string };
        }>('/dsh/migrate', { method: 'POST', body: JSON.stringify({ dir }) }).then(r => r.data),
};
