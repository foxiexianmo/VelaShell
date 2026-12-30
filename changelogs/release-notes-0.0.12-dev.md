本次更新修复从 Windows 拖入终端文件栏时的权限问题，支持完整加载并编辑大型文本文件，并按终端整理传输记录。

## ✨ 重点更新

- **上传到受保护目录**。从资源管理器拖入文件或文件夹、本地栏拖入和点击「上传」都先走 SFTP。开启「设置 → 终端 → 所有命令以 sudo 身份执行」后，若服务器拒绝检查目标、创建目录或打开上传文件，客户端会通过同一 SSH 连接尝试免交互提权。需要输入密码时停止。
  - 同名策略继续生效。提权上传从头传输，请为完整文件预留空间。只在允许覆盖时替换普通文件，新文件通常归 root 所有。
  - `1bdf9ca6` · [代码 PR #1](https://github.com/foxiexianmo/VelaShell/pull/1)
- **大文件编辑**。超过 5 MiB 的远端文本仍先预览末尾。点击「完整加载并编辑」后可取消下载。加载成功后进入纯文本编辑并关闭自动刷新。保存时若远端文件有变化或无法核实修改时间，先确认再上传。
  - `0a4de63e` · [代码 PR #1](https://github.com/foxiexianmo/VelaShell/pull/1)

## 🖥️ 终端与工具窗口

- **按终端分组查看传输记录**。可折叠分组、按路径搜索、只看当前终端或失败记录。筛选不影响传输任务。自绘窗口的关闭键统一贴齐标题栏右上角。
  - `28ad414d` · [代码 PR #1](https://github.com/foxiexianmo/VelaShell/pull/1)

## 🔐 安全与隐私

- **SSH 命令和文件操作**。启用全局 sudo 后，非 root 后台命令使用 `sudo -n`。普通插件命令提权需逐条确认。远端复制和 Windows 外拖仅在读取普通文件被拒且能核实来源时尝试提权读取。提权上传拒绝符号链接，校验长度并等待提交回执。
  - `28ad414d`、`1bdf9ca6` · [代码 PR #1](https://github.com/foxiexianmo/VelaShell/pull/1)

## 🐛 修复与稳定性

- **改名后切换目录**。文件列表回收旧行后再恢复焦点，避免上一目录的选中行残留。
  - `28ad414d` · [代码 PR #1](https://github.com/foxiexianmo/VelaShell/pull/1)

## 📚 文档与生态

- 同步中英文用户手册、交互规格和设置审计。
  - `60f4dc6`、`d925c12`、`309254a` · [velashell-docs PR #1](https://github.com/foxiexianmo/velashell-docs/pull/1)

## ✅ 验证

- 本次上传修复的 Windows .NET 11 Debug 定向测试共 591 项通过，0 失败、0 跳过，包括 4 项 SSH 环回测试。WSL 普通账号实测上传脚本，覆盖二进制、空文件、同名、长度异常、符号链接和并发修改。实际 sudo 要求密码时退出，未写入目标。
- 本机 win-x64 自包含 Release 构建 0 警告、0 错误。核对版本、运行时和 57 个插件镜像文件。未连接用户服务器，未实测免密 sudo 成功上传或运行全量回归。

## 🔗 相关变更

- [自 0.0.11-dev 以来的代码改动](https://github.com/foxiexianmo/VelaShell/compare/482d9880606e0c84229693f3d389c68c3cd33490...1bdf9ca64dd78b22e607444e92741177d5fe0cff)
- [配套文档改动](https://github.com/foxiexianmo/velashell-docs/compare/b1bd25e24174bfbf833158bd7eed2a733773b461...309254aa277610347c7ac9385f46c133a24297ff)
