/**
 * AI 模式前端 API 封装。
 *
 * 后端接口（均经 VITE_API_HOST/VITE_API_PORT 派生的 API_BASE，默认 localhost:37019）：
 *   GET  /ai/config                  读取配置（ApiKey 只回显是否存在）
 *   PUT  /ai/config                  保存配置
 *   GET  /ai/models                  拉取当前来源的模型清单
 *   POST /ai/chat                    发起一轮 AI 分析（支持传错误上下文）
 *   GET  /ai/proposals               待审核变更列表
 *   POST /ai/proposals/{id}/approve  通过并执行（唯一真正落盘的入口）
 *   POST /ai/proposals/{id}/reject   拒绝（不触碰磁盘）
 *   GET  /ai/suggest                 服务端报错后的 AI 提示
 *   GET  /ai-tools/mod/{modId}       模组存在性 / 版本号查询（AI 也可调用）
 */

const API_BASE = `http://localhost:${import.meta.env.VITE_API_PORT || '37019'}`;

async function request<T>(path: string, init?: RequestInit): Promise<T> {
    const response = await fetch(`${API_BASE}${path}`, {
        ...init,
        headers: {
            'Content-Type': 'application/json',
            ...(init?.headers ?? {}),
        },
        signal: AbortSignal.timeout(180_000),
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

export interface AiConfigView {
    enabled: boolean;
    provider: 'free' | 'opencode' | 'custom';
    baseUrl: string;
    model: string;
    autoSuggest: boolean;
    maxRounds: number;
    timeoutSeconds: number;
    hasApiKey: boolean;
    apiKeyHint: string;
    effectiveBaseUrl: string;
    effectiveModel: string;
}

export interface AiModelOption {
    id: string;
    name: string;
    free: boolean;
}

export interface AiProposalView {
    id: string;
    kind: 'file_write' | 'mod_download';
    title: string;
    reason: string;
    status: 'pending' | 'approved' | 'rejected' | 'failed';
    createdAt: string;
    decidedAt?: string;
    path?: string;
    url?: string;
    fileName?: string;
    targetDir?: string;
    content?: string;
    error?: string;
    appliedBytes?: number;
}

export interface AiChatResult {
    reply: string;
    proposals: AiProposalView[];
    trace: string[];
    provider: string;
    model: string;
}

export interface AiPreset {
    id: string;
    name: string;
    baseUrl: string;
    needsKey: boolean;
    defaultModel?: string;
    note?: string;
}

export interface AiSuggestResult {
    enabled: boolean;
    autoSuggest: boolean;
    suggest: boolean;
    errorCount: number;
    latestError?: {
        id: string;
        message: string;
        detail?: string;
        level: string;
        timestamp: string;
    };
    provider: string;
    model: string;
}

export interface AiModQuery {
    exists: boolean;
    modId: string;
    versions: string[];
    localFiles: Array<{ fileName: string; filePath: string; modId?: string; version?: string; loader?: string }>;
    galaxy?: { exists: boolean; clientOk: boolean; serverOk: boolean; status?: string } | null;
    note?: string;
}

export const aiApi = {
    getConfig: () => request<{ status: number; data: AiConfigView }>('/ai/config').then(r => r.data),

    saveConfig: (config: Partial<AiConfigView> & { apiKey?: string }) =>
        request<{ status: number; data: AiConfigView }>('/ai/config', {
            method: 'PUT',
            body: JSON.stringify(config),
        }).then(r => r.data),

    getPresets: () =>
        request<{ status: number; data: AiPreset[] }>('/ai/presets').then(r => r.data),

    getModels: () =>
        request<{ status: number; data: { provider: string; effectiveModel: string; models: AiModelOption[] } }>(
            '/ai/models',
        ).then(r => r.data),

    chat: (message: string, errorContext?: string) =>
        request<{ status: number; data: AiChatResult }>('/ai/chat', {
            method: 'POST',
            body: JSON.stringify({ message, errorContext }),
        }).then(r => r.data),

    getProposals: () =>
        request<{ status: number; data: AiProposalView[] }>('/ai/proposals').then(r => r.data),

    approve: (id: string) =>
        request<{ status: number; data: { id: string; status: string; error?: string; appliedBytes?: number } }>(
            `/ai/proposals/${id}/approve`,
            { method: 'POST' },
        ).then(r => r.data),

    reject: (id: string) =>
        request<{ status: number; data: { id: string; status: string } }>(`/ai/proposals/${id}/reject`, {
            method: 'POST',
        }).then(r => r.data),

    suggest: () => request<{ status: number; data: AiSuggestResult }>('/ai/suggest').then(r => r.data),

    queryMod: (modId: string, dir?: string) =>
        request<{ status: number; data: AiModQuery }>(
            `/ai-tools/mod/${encodeURIComponent(modId)}${dir ? `?dir=${encodeURIComponent(dir)}` : ''}`,
        ).then(r => r.data),
};
