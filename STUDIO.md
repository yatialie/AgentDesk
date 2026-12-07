# AgentDesk 进阶说明

日常操作和下载见 [新手说明](README.md)。

## 从源码构建

在 Windows x64 安装 .NET 8 SDK、带有 npm 的 Node.js 22.13 或更新版本。在仓库根目录运行以下命令。构建需要联网恢复 NuGet 和 npm 依赖。

```powershell
dotnet publish .\src\AgentDesk.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o .\dist\AgentDesk-0.5.3
```

运行 `dist\AgentDesk-0.5.3\AgentDesk.exe`。整个目录共同组成发行包。

```powershell
dotnet build .\src\AgentDesk.csproj -c Release
.\third-party\node\node.exe --test --test-concurrency=1 'tools/*.test.cjs'
dotnet run --project .\tools\StudioDesktopChecks -c Release
```

自动检查使用临时工程和模拟 Agent 回执。编辑器集成测试需要对应软件，可通过 `STUDIO_TEST_EDITORS=1` 或 `STUDIO_TEST_UNREAL=1` 单独启用。

## 模式和任务

- 左上角切换 Desk 或 Studio。工作空间按创建时的模式归类，重新选择已登记的目录会打开原有空间。
- 任务可以设置前置依赖。成员提交后进入待验收，验收通过才会放行后续任务。退回修改需要填写意见。
- 「设置」里的手册分为内置、全局与空间设置。空间设置优先，保存后从下一回合生效。「协作记录」可查看后续回合实际使用的手册与提示。
- Codex 从 PATH 或 Codex 桌面应用中查找 CLI。Desk 的 Codex 回合可写入工作区。Studio 的 Codex 使用只读回合，通过编辑器适配器执行编辑器操作。TRAE 沿用它本身的登录和工具审批设置。

## 接入其他助手

在目标空间点「MCP 接入配置」。把配置中的 `MyAgent` 换成成员名，在支持 stdio MCP 的客户端注册。外部成员用 `agent_join` 加入，用 `inbox_read` 接收消息。它们需要自己轮询收件箱。内置的 Codex 和 TRAE 支持自动调度。同一 Windows 用户下的客户端处于同一信任范围。

| 用途 | 工具 |
| --- | --- |
| 空间、手册和消息 | `workspace_inspect`、`agent_join`、`handbook_read`、`inbox_read`、`agent_message`、`turn_sync` |
| 派单、进度和交付 | `task_assign`、`task_update` |
| Blender | `blender_build`、`blender_export_scene`、`blender_inspect` |
| Unity | `unity_import`、`unity_inspect` |
| Unreal Engine | `unreal_import`、`unreal_inspect`、`unreal_review` |
| 编辑器与资产状态 | `editor_selection`、`job_get`、`asset_inspect`、`asset_preview`、`asset_review` |

以当前空间的 `tools/list` 返回值为准。编辑器作业用固定的 `request_id` 重试，避免重复提交。任务进度可用 `task_update` 的 `work` 提供 `completed`、`total`、`unit`，也可以只提交当前步骤说明。

## 配置游戏编辑器

应用会尝试检测编辑器安装路径。也可以在启动前用 `AGENTDESK_BLENDER`、`AGENTDESK_UNITY`、`AGENTDESK_UNREAL` 设置对应可执行文件的完整路径。Maya 提供协作手册。可调用的编辑器适配器见上表。

## 源码目录

| 目录 | 内容 |
| --- | --- |
| `src/` | Windows 桌面界面、调度器和本机文件编辑 |
| `studio/` | MCP 服务、空间数据库、助手接入和编辑器适配器 |
| `bridge/` | TRAE CN 工作窗口扩展 |
| `viewer/` | 内置文件查看器的前端 |
| `tools/` | 自动测试和回放导出工具 |
