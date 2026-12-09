# 盘管家（PanGuardian v2）

面向 Windows 10 / 11 的本地 C 盘空间治理与 AI 诊断工具，采用 **本地确定性安全红线 + 可选 OpenAI 兼容 AI 语义诊断** 的混合架构。

## 核心能力

- **全盘与专项空间扫描**
  - 快速扫描与深度穿透扫描（支持取消与进度条，跳过目录联接防重复统计）。
  - 覆盖系统缓存与组件（`%TEMP%`、`WinSxS`、`SoftwareDistribution`、`CBS`、`CrashDumps`）、开发与 AI 工具缓存（`uv`、`npm-cache`、`pip`、`WinGet`、Codex 旧运行时、Electron `*-updater`、旧日志）、浏览器真缓存（仅 `Cache`/`Code Cache`/`GPUCache`，严格保留登录态与 Cookie）、微信 3.x/4.x 与企业微信。
  - 基于 SQLite（`%LocalAppData%\PanGuardian\panguardian.db`）保存历史快照，展示两次扫描间的真实空间变化。
- **安全清理与实测核验**
  - 本地 `SafetyGuard` 硬拦截系统核心目录、个人文档/图片、微信聊天数据库、含 `.exe/.dll` 的程序内核目录以及 `RebootPending` 状态下的 Windows 更新缓存。
  - 每次清理前后重新实测目录大小与磁盘可用空间差值，杜绝“假成功”；支持移入回收站后自动清空以立即释放空间，以及按需 UAC 提权执行官方 `DISM /StartComponentCleanup`。
  - 桌面/下载旧大文件仅提供安全归档（复制 + 大小校验后再移出）。
- **微信与企业微信无损迁移**
  - 精细隔离媒体附件目录（`FileStorage` / `attach`）与受保护的聊天数据库（`Msg` / `db_storage`）。
  - 自动探测可用空间最大的 NTFS 非系统盘（不再写死 `D:\`），复制、切换、回滚三步均强制校验应用进程退出与空间余量。
  - 通过原生 Win32 `DeviceIoControl` 创建 NTFS 目录联接（无 `cmd.exe` 命令拼接风险），支持一键回滚。
- **可选 OpenAI 兼容 AI 深度诊断**
  - 支持在设置页手动填写任意 OpenAI 兼容接口的 `Base URL`、`API Key` 与 `Model`（无预设厂商绑定），密钥通过 Windows DPAPI 加密存储在本地用户目录，绝不明文落盘。
  - 仅发送脱敏后的目录结构元数据（可先预览、自动隐藏用户名、不传文件内容），模型结论仍会经本地 `SafetyGuard` 二次核验。

## 本地构建、测试与运行

```powershell
dotnet build .\PanGuardian.sln
dotnet test .\src\PanGuardian.Tests\PanGuardian.Tests.csproj
dotnet run --project .\src\PanGuardian.App\PanGuardian.App.csproj
```

## AI 整盘治理最佳实践

1. 先运行“深度扫描刷新”，让本地扫描器建立系统盘、空间来源、重点目录和真实清理候选的完整事实基线。
2. 在“AI 整盘治理”页点击“AI 整盘分析并生成清理方案”。AI 会一次汇总整个系统盘，而不是要求逐目录点击诊断。
3. 核对整盘结论、执行策略、重点目录建议，以及“等待确认的执行项目”列表。AI 可选择本地扫描候选，也可把已扫描目录下真实存在的 `.tmp`、`Cache`、`Logs` 等白名单直接子目录转为执行项。
4. 默认使用回收站模式；确认不再需要恢复时才开启“彻底删除”。点击“确认并执行 AI 清理方案”，本地清理引擎会再次逐项执行安全校验。
5. 查看实测报告：成功、失败、红线拦截数量，目录清理前后大小和磁盘可用空间净变化。模型估算不会作为清理成功依据。

整盘 AI 每轮提供 16384 输出 token；遇到 `finish_reason=length` 会自动续写并拼接 JSON，最多 4 轮，以适应目录更多的电脑。每次请求最长等待 5 分钟，不完整方案绝不会进入清理执行器。

“单目录 AI 复查”仅用于对特殊目录进一步追问，不是整盘清理的必经步骤。AI 不能执行任意命令，也不能提供任意删除路径；个人数据、聊天数据库、凭据、程序内核、目录联接、系统级/管理员/DISM/归档操作不会进入 AI 自动执行计划。
## 项目分层

- `PanGuardian.Contracts`：跨层 DTO 与数据契约
- `PanGuardian.Domain`：领域枚举与核心接口
- `PanGuardian.Infrastructure`：SQLite 快照与迁移状态存储、Windows DPAPI 密钥存储、原生 Win32 平台服务、OpenAI 兼容诊断客户端
- `PanGuardian.Adapters`：系统/开发与 AI 缓存/浏览器/微信/企微/桌面下载专项适配器
- `PanGuardian.Application`：`SafetyGuard` 红线引擎、全盘扫描、实测核验清理、无损迁移与回滚编排
- `PanGuardian.App`：极简浅色侧边栏 WPF 桌面端
- `PanGuardian.Tests`：xUnit 自动化单元测试
