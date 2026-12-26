# 显存管家 (GPU Guardian)

[![License: GPL v3](https://img.shields.io/badge/License-GPLv3-blue.svg)](./LICENSE)
[![Platform](https://img.shields.io/badge/Platform-Windows%2010%2F11%20x64-0078D6.svg)](#)
[![Runtime](https://img.shields.io/badge/.NET%20Framework-4.x%20(built--in)-512BD4.svg)](#)

一款轻量、零第三方依赖的 **Windows 显卡显存控制桌面工具**（单文件 `.exe`，约 `175 KB`）。  
专为「同一台 NVIDIA 显卡既跑本地大模型 / 语音转写，又日常办公打游戏」的场景设计：**一键释放显存、绝不误杀日常软件、现场快照一键恢复**。

> A lightweight, zero-dependency Windows desktop controller (WinForms + custom dark UI, single `.exe` built with the built-in .NET Framework 4.x `csc.exe`) to monitor NVIDIA GPU telemetry, cleanly stop local AI backends & background GPU jobs before gaming, protect desktop apps from accidental termination, and restore your previous session snapshot with global hotkeys.

---

## 核心功能

- **实时显卡遥测（深色自绘 UI + 高 DPI 适配）**
  - 动态读取显卡型号、驱动版本、显存已用 / 空闲 / 总量、核心利用率、温度、实时功耗 / 功耗上限与风扇转速。
  - 内置近 3 分钟显存与核心利用率双曲线走势图，原生支持 150% / Per-Monitor V2 高 DPI 缩放与 Windows 11 深色圆角标题栏。
  - 自定义双缓冲深色列表与超细滚动条，只读展示其他占用 GPU 的程序（带友好名称、实例计数与悬浮 PID 提示）。
- **一键让路 & 快照回场（全局热键）**
  - `Ctrl + Alt + F9`（**一键释放显卡**）：保存当前运行快照后，停止后台计算任务、推理后端、网关与 Embedding 服务；先结束守护脚本防止子进程自动复活。
  - `Ctrl + Alt + F10`（**恢复上次状态**）：智能区分「释放导致的暂停」与「用户手动暂停」，按快照恢复网关（并校验 `/v1/models` 后后台预热模型）或续跑后台任务。
- **精细控制**
  - 支持「仅卸载模型 (留网关)」「启动网关」「继续任务」「暂停 (当前完)」「暂停 (立即存断点)」。
  - 可选联动 Windows 计划任务，在停止限功率后台任务时自动恢复显卡默认功耗墙。
- **安全保护机制（白名单特征匹配，绝不盲杀端口）**
  - 仅按**进程名 + 命令行特征**识别受管模型/任务进程；端口号仅作辅助发现线索。
  - 内置保护名单（桌面外壳、浏览器、聊天软件、Steam 等），且支持在 `state\config.json` 中自定义扩展 `protectedProcessNames` 与 `protectedCmdKeywords`。
  - 绝不会结束占用 Embedding 端口的非模型程序（仅提示警告）。
- **托盘常驻与日志落盘**
  - 动态状态圆点托盘图标、深色右键菜单、单实例唤醒（隐藏在托盘时双击桌面图标也能唤回窗口）、可选开机自启。
  - 运行日志自动落盘至 `state\guardian.log`（超过 `2 MB` 自动滚动截断）。

---

## 快速使用

### 方式一：直接下载 Release（推荐）

前往 [Releases](../../releases) 下载 `GpuGuardian-v2.0.0-win-x64.zip`（或单独下载 `GpuGuardian.exe`），解压到任意目录双击运行即可。

- **开箱即用**：无需配置即可查看实时显存/功耗曲线、托盘常驻、其他 GPU 进程保护列表，并使用 `Ctrl+Alt+F9` 停止常见本地推理进程（如 `llama-server`、`ollama_llama_server`、`koboldcpp`、`vllm`、`strata`、`basalt`、`gateway.py`、`embedding_server.py`、`run_subtitles_gpu.py`）。
- **按需配置外部脚本与路径**：将 `config.example.json` 复制为 `state\config.json`（与 `GpuGuardian.exe` 同级的 `state` 目录），按需填写你的启动脚本、监听端口、后台任务目录、保护名单或功率恢复计划任务即可。

### 方式二：从源码编译（无需安装 Visual Studio / NuGet）

Windows 10/11 自带 .NET Framework 4.x 编译器 `csc.exe`，在仓库根目录执行：

```powershell
# 仅编译 dist\GpuGuardian.exe
.\build.ps1

# 编译并生成 Release 压缩包
.\build.ps1 -MakeZip -Version 2.0.0
```

### 命令行参数

- `--minimized`：启动时直接常驻右下角托盘，不弹主窗口（开机自启使用）。
- `--selftest`：纯只读采集一次状态并写入 `state\selftest.txt` 后退出（不弹窗、不抢单实例锁）。

---

## 配置项说明（`state\config.json`）

| 字段 | 作用 |
| --- | --- |
| `gatewayUrl` / `gatewayPort` / `gatewayStartScript` / `gatewayKeyword` | 本地统一网关地址、端口、启动脚本与命令行识别词 |
| `backendPorts` / `backendProcessPrefixes` / `backendCmdKeywords` | 内部推理后端端口范围、进程名前缀与 Python 命令行关键字 |
| `standalonePorts` / `standaloneScripts` | 直连模型端口列表及对应启动脚本映射（端口字符串 -> 脚本路径） |
| `embeddingPort` / `embeddingStartScript` / `embeddingKeyword` | Embedding 向量服务端口、启动脚本与识别关键字 |
| `taskName` / `taskBaseDir` / `taskRunDir` / `taskCtlScript` | 后台 GPU 批处理任务（如 Whisper 字幕转写）显示名、目录与控制脚本 |
| `taskProcessKeyword` / `taskHelperKeywords` / `taskShardRegex` | 后台任务 worker、守护脚本识别词与分片号正则 |
| `powerRestoreEnabled` / `powerDefaultWatts` / `powerRestoreTaskName` | 是否启用停任务后通过 Windows 计划任务自动恢复默认功率上限 |
| `protectedProcessNames` / `protectedCmdKeywords` | 绝对保护名单（命中后永不结束） |
| `clientName` / `defaultWarmupModel` | 客户端显示名及网关预热默认模型别名 |

> **提示**：`state/` 目录已在 `.gitignore` 中排除，个人配置、快照与日志不会被提交到版本库。

---

## 系统要求

- Windows 10 / 11 64 位
- .NET Framework 4.x（系统自带）
- NVIDIA 显卡驱动及 `nvidia-smi`（用于实时遥测与计算进程查询）

---

## 开源协议

本项目基于 **[GNU General Public License v3.0 (GPL-3.0-or-later)](./LICENSE)** 开源发布。  
你可以自由使用、学习、修改与再分发本项目，但在分发修改版本或衍生作品时必须同样以 GPL-3.0 协议开放源代码。
