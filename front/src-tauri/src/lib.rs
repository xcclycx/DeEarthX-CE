// Learn more about Tauri commands at https://tauri.app/develop/calling-rust/
#[allow(unused_imports)]
use tauri_plugin_opener::OpenerExt;

use std::path::PathBuf;
use std::process::{Child, Command, Stdio};
use std::sync::Mutex;

use tauri::Manager;

/// 后端可执行文件名（按平台）。
#[cfg(windows)]
const CORE_NAME: &str = "core.exe";
#[cfg(not(windows))]
const CORE_NAME: &str = "core";

/// 持有由 UI 启动的后端子进程，退出/重启时负责回收，避免 Linux 上残留孤儿进程。
struct BackendProcess(Mutex<Option<Child>>);

#[tauri::command]
fn greet(name: &str) -> String {
    format!("Hello, {}! You've been greeted from Rust!", name)
}

/// 解析当前 UI 应该使用的后端路径。
///
/// 打包后（deb/msi）：资源目录 `binaries/core`（与 .NET 依赖 DLL 同目录）。
/// 开发/绿色版：可执行文件同目录 `core`。
fn resolve_core_path(app: &tauri::AppHandle) -> Result<PathBuf, String> {
    let mut candidates: Vec<PathBuf> = Vec::new();

    // 绿色版/便携版/覆盖升级：exe 同目录的 core 一定是与当前 UI 一起交付的副本，必须优先。
    // 否则在「装过旧版 deb、又运行新版绿色包」的机器上，会先命中系统残留的旧 core 并崩溃。
    if let Ok(exe) = std::env::current_exe() {
        if let Some(dir) = exe.parent() {
            candidates.push(dir.join(CORE_NAME));
        }
    }

    // 安装版（deb/msi）：exe 同目录没有 core，回落到资源目录 binaries/core。
    if let Ok(resource_dir) = app.path().resource_dir() {
        candidates.push(resource_dir.join("binaries").join(CORE_NAME));
    }

    candidates
        .iter()
        .find(|p| p.exists())
        .cloned()
        .ok_or_else(|| {
            let tried = candidates
                .iter()
                .map(|p| p.display().to_string())
                .collect::<Vec<_>>()
                .join("、");
            format!("未找到后端程序，已尝试: {tried}")
        })
}

/// 返回当前 UI 期望使用的后端路径，供前端判断端口上运行的是不是配套副本。
#[tauri::command]
fn backend_path(app: tauri::AppHandle) -> Result<String, String> {
    resolve_core_path(&app).map(|p| p.display().to_string())
}

/// 启动同目录/资源目录下的后端 core（跨平台）。
#[tauri::command]
fn spawn_backend(app: tauri::AppHandle, state: tauri::State<BackendProcess>) -> Result<u32, String> {
    let core = resolve_core_path(&app)?;
    let work_dir = core
        .parent()
        .ok_or_else(|| "无法定位后端目录".to_string())?
        .to_path_buf();

    // 若已有实例先结束，避免端口冲突。
    {
        let mut guard = state.0.lock().map_err(|e| format!("状态锁失败: {e}"))?;
        if let Some(mut child) = guard.take() {
            let _ = child.kill();
            let _ = child.wait();
        }
    }

    // 工作目录必须是 core 所在目录：.NET 依赖 DLL 需要与 core 同级。
    let child = Command::new(&core)
        .current_dir(&work_dir)
        .stdout(Stdio::null())
        .stderr(Stdio::null())
        .spawn()
        .map_err(|e| format!("启动后端失败 ({}): {e}", core.display()))?;

    let pid = child.id();
    {
        let mut guard = state.0.lock().map_err(|e| format!("状态锁失败: {e}"))?;
        *guard = Some(child);
    }

    Ok(pid)
}

/// 停止由 UI 启动的后端。
#[tauri::command]
fn kill_backend(state: tauri::State<BackendProcess>) -> Result<(), String> {
    let mut guard = state.0.lock().map_err(|e| format!("状态锁失败: {e}"))?;
    if let Some(mut child) = guard.take() {
        let _ = child.kill();
        let _ = child.wait();
    }
    Ok(())
}

/// 读取指定 PID 的可执行文件名。
fn process_name(pid: u32) -> Option<String> {
    #[cfg(target_os = "linux")]
    {
        let link = format!("/proc/{pid}/exe");
        return std::fs::read_link(link)
            .ok()
            .and_then(|target| target.file_name().map(|n| n.to_string_lossy().to_string()));
    }

    #[cfg(target_os = "macos")]
    {
        let out = Command::new("ps")
            .args(["-p", &pid.to_string(), "-o", "comm="])
            .output()
            .ok()?;
        let text = String::from_utf8_lossy(&out.stdout).trim().to_string();
        return text.rsplit('/').next().map(|s| s.to_string());
    }

    #[cfg(windows)]
    {
        let out = Command::new("tasklist")
            .args(["/FI", &format!("PID eq {pid}"), "/FO", "CSV", "/NH"])
            .output()
            .ok()?;
        let text = String::from_utf8_lossy(&out.stdout);
        return text.split(',').next().map(|s| s.trim().trim_matches('"').to_string());
    }

    #[allow(unreachable_code)]
    None
}

/// 结束一个**非本次 UI 启动的**旧后端进程（例如用户先前手动运行的 core）。
///
/// 只允许结束可执行文件名为 core / core.exe 的进程，避免误杀其它程序。
#[tauri::command]
fn kill_backend_pid(pid: u32) -> Result<(), String> {
    if pid <= 1 {
        return Err(format!("拒绝结束非法 PID: {pid}"));
    }

    let name = process_name(pid).ok_or_else(|| format!("无法识别进程 {pid}"))?;
    let lower = name.to_ascii_lowercase();
    if lower != "core" && lower != "core.exe" {
        return Err(format!("拒绝结束非后端进程: {name} (PID {pid})"));
    }

    #[cfg(unix)]
    {
        let status = Command::new("kill")
            .arg(pid.to_string())
            .status()
            .map_err(|e| format!("调用 kill 失败: {e}"))?;
        if !status.success() {
            return Err(format!("结束进程 {pid} 失败"));
        }
        return Ok(());
    }

    #[cfg(windows)]
    {
        let status = Command::new("taskkill")
            .args(["/F", "/PID", &pid.to_string()])
            .status()
            .map_err(|e| format!("调用 taskkill 失败: {e}"))?;
        if !status.success() {
            return Err(format!("结束进程 {pid} 失败"));
        }
        return Ok(());
    }

    #[allow(unreachable_code)]
    Err("当前平台不支持结束进程".to_string())
}

/// 查找监听指定 TCP 端口的进程 PID（跨平台）。
fn find_pids_listening_on(port: u16) -> Vec<u32> {
    #[cfg(target_os = "linux")]
    {
        // 1) 从 /proc/net/tcp{,6} 找到 LISTEN socket 的 inode
        let needle = format!(":{}", format!("{port:04X}"));
        let mut inodes: Vec<String> = Vec::new();
        for file in ["/proc/net/tcp", "/proc/net/tcp6"] {
            let Ok(content) = std::fs::read_to_string(file) else {
                continue;
            };
            for line in content.lines().skip(1) {
                let cols: Vec<&str> = line.split_whitespace().collect();
                // [1]=local_address [3]=state(0A=LISTEN) [9]=inode
                if cols.len() > 9 && cols[3] == "0A" && cols[1].to_uppercase().ends_with(&needle) {
                    inodes.push(cols[9].to_string());
                }
            }
        }
        if inodes.is_empty() {
            return Vec::new();
        }

        // 2) 扫描 /proc/<pid>/fd，找持有该 socket 的进程
        let mut pids = Vec::new();
        let Ok(entries) = std::fs::read_dir("/proc") else {
            return pids;
        };
        for entry in entries.flatten() {
            let Ok(pid) = entry.file_name().to_string_lossy().parse::<u32>() else {
                continue;
            };
            let Ok(fds) = std::fs::read_dir(format!("/proc/{pid}/fd")) else {
                continue;
            };
            for fd in fds.flatten() {
                let Ok(target) = std::fs::read_link(fd.path()) else {
                    continue;
                };
                let text = target.to_string_lossy();
                if let Some(rest) = text.strip_prefix("socket:[") {
                    let inode = rest.trim_end_matches(']');
                    if inodes.iter().any(|i| i == inode) {
                        pids.push(pid);
                        break;
                    }
                }
            }
        }
        return pids;
    }

    #[cfg(windows)]
    {
        let Ok(out) = Command::new("netstat").args(["-ano", "-p", "tcp"]).output() else {
            return Vec::new();
        };
        let text = String::from_utf8_lossy(&out.stdout);
        let needle = format!(":{port}");
        let mut pids = Vec::new();
        for line in text.lines() {
            let cols: Vec<&str> = line.split_whitespace().collect();
            if cols.len() >= 5
                && cols[1].ends_with(&needle)
                && cols[3].eq_ignore_ascii_case("LISTENING")
            {
                if let Ok(pid) = cols[4].parse::<u32>() {
                    pids.push(pid);
                }
            }
        }
        return pids;
    }

    #[cfg(target_os = "macos")]
    {
        let Ok(out) = Command::new("lsof")
            .args(["-nP", &format!("-iTCP:{port}"), "-sTCP:LISTEN", "-t"])
            .output()
        else {
            return Vec::new();
        };
        return String::from_utf8_lossy(&out.stdout)
            .lines()
            .filter_map(|l| l.trim().parse::<u32>().ok())
            .collect();
    }

    #[allow(unreachable_code)]
    Vec::new()
}

/// 结束监听指定端口的旧后端进程。
///
/// 用于「旧版 core 不汇报 PID」的情况：从端口反查监听进程，校验进程名后再结束。
#[tauri::command]
fn kill_backend_on_port(port: u16) -> Result<u32, String> {
    let pids = find_pids_listening_on(port);
    if pids.is_empty() {
        return Err(format!("端口 {port} 上未找到监听进程"));
    }

    let mut killed = 0u32;
    for pid in pids {
        if pid > 1 && kill_backend_pid(pid).is_ok() {
            killed += 1;
        }
    }

    if killed == 0 {
        Err(format!("端口 {port} 上的进程不是后端，已拒绝结束"))
    } else {
        Ok(killed)
    }
}

#[cfg_attr(mobile, tauri::mobile_entry_point)]
pub fn run() {
    tauri::Builder::default()
        .plugin(tauri_plugin_dialog::init())
        .plugin(tauri_plugin_notification::init())
        .plugin(tauri_plugin_shell::init())
        .plugin(tauri_plugin_store::Builder::new().build())
        .plugin(tauri_plugin_opener::init())
        .manage(BackendProcess(Mutex::new(None)))
        .invoke_handler(tauri::generate_handler![
            greet,
            backend_path,
            spawn_backend,
            kill_backend,
            kill_backend_pid,
            kill_backend_on_port
        ])
        .on_window_event(|window, event| {
            // 窗口关闭时回收后端子进程，避免残留实例占用 37019 端口。
            if matches!(event, tauri::WindowEvent::Destroyed) {
                if let Some(state) = window.try_state::<BackendProcess>() {
                    if let Ok(mut guard) = state.0.lock() {
                        if let Some(mut child) = guard.take() {
                            let _ = child.kill();
                            let _ = child.wait();
                        }
                    }
                }
            }
        })
        .run(tauri::generate_context!())
        .expect("error while running tauri application");
}
