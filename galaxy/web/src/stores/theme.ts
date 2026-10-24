import { defineStore } from 'pinia'
import { ref, watch } from 'vue'

export type ThemeMode = 'light' | 'dark' | 'system'

const STORAGE_KEY = 'galaxy-theme'

function resolveSystem(): 'light' | 'dark' {
  if (typeof window === 'undefined') return 'light'
  return window.matchMedia?.('(prefers-color-scheme: dark)').matches ? 'dark' : 'light'
}

function applyTheme(effective: 'light' | 'dark') {
  if (typeof document === 'undefined') return
  const root = document.documentElement
  root.setAttribute('data-theme', effective)
  root.style.colorScheme = effective
}

export const useThemeStore = defineStore('theme', () => {
  const mode = ref<ThemeMode>((localStorage.getItem(STORAGE_KEY) as ThemeMode) || 'system')
  const effective = ref<'light' | 'dark'>(resolveSystem())

  function update() {
    if (mode.value === 'system') {
      effective.value = resolveSystem()
    } else {
      effective.value = mode.value
    }
    applyTheme(effective.value)
  }

  function setMode(next: ThemeMode) {
    mode.value = next
    localStorage.setItem(STORAGE_KEY, next)
    update()
  }

  function toggle() {
    // 三态循环：dark → light → system（或反向），这里采用 light/dark 之间切换最直观。
    setMode(effective.value === 'dark' ? 'light' : 'dark')
  }

  const isDark = () => effective.value === 'dark'

  // 监听系统偏好变化（仅在 system 模式下生效）
  if (typeof window !== 'undefined') {
    const mq = window.matchMedia?.('(prefers-color-scheme: dark)')
    mq?.addEventListener?.('change', () => {
      if (mode.value === 'system') update()
    })
  }

  watch(mode, update, { immediate: true })

  return { mode, effective, setMode, toggle, isDark, update }
})