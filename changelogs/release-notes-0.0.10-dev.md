本次更新改进终端工具浮窗、文件传输和文本着色。可以单独拖出一个工具标签，也可以拖动整个浮窗，在终端四侧停靠。

## ✨ 重点更新

- **工具浮窗随鼠标移动**。在 Windows 上，把底部标签拖出标签栏只会拆出该工具，同组其他工具留在原处。拖动标题栏或点阵可移动整组。
  - 首次拖出就能看到半透明浮窗。拖到终端四侧可分割停靠，拖到其他工具组中央可合组。在空白处松手保留浮窗，按 Esc 取消移动。
  - `df080adb`、`be2888da` · [代码 PR #1](https://github.com/foxiexianmo/VelaShell/pull/1)
- **双击浮窗标题栏可最大化或还原**。双击已停靠的工具标签仍可浮动该工具。在普通或最大化状态下，点击「恢复到原停靠位置」可将整组放回。
  - `05fa8dc7` · [代码 PR #1](https://github.com/foxiexianmo/VelaShell/pull/1)

## 🖥️ 终端与文件管理

### 选区着色与规则管理

- 在终端正文中选中单行文本，按 Shift 加鼠标右键，可设置前景色或背景色。已保存的连接使用连接级规则，本地和未保存的会话只对当前标签生效。
- 在「工具 → 文本着色器」中可添加、编辑或删除高亮规则。清除整组需要确认，离线连接也能编辑。
  - `07cb7255`、`80e4bfa6` · [代码 PR #1](https://github.com/foxiexianmo/VelaShell/pull/1)

### 上传与导航

- 上传映射按远端目录分组。可以重新绑定本地目录，在当前会话中检查远端目录并重新检测失效项。
  - `3e7b22af` · [代码 PR #1](https://github.com/foxiexianmo/VelaShell/pull/1)
- 确认上传后，传输工具在扫描前打开，保留覆盖和空间不足确认。传输结束后窗口保持打开，手动关闭窗口不影响当前批次。
  - `2530820a` · [代码 PR #1](https://github.com/foxiexianmo/VelaShell/pull/1)
- 本地和远端文件栏支持鼠标侧键前进、后退。远端导航和终端操作移到左侧，当前分区的可用空间及总容量显示在主状态栏。
  - `a35f9caa`、`1c367a0c` · [代码 PR #1](https://github.com/foxiexianmo/VelaShell/pull/1)

## 🐛 修复与稳定性

- Windows 管理员终端启动时若连续调整大小，首段输出到达时会再次应用最后一次请求的行列数，避免窗口大小与终端内容不一致。
- 单独更新重连设置的迁移标记不会再产生「常规」设置变更记录。完成迁移后，从旧版 Gist 拉取设置也能保留用户选定的 3 次重试、5 秒间隔。
  - `3eb686df` · [代码 PR #1](https://github.com/foxiexianmo/VelaShell/pull/1)

## ⚠️ 升级说明 / 不兼容变更

无需要用户额外操作的不兼容变更。

## 📚 文档与生态

- 更新[中文手册](../manual.md)、[英文手册](../manual.en.md)和[设计规范](../DESIGN.md)，同步中英文交互规格与架构说明。
- 文档仓库提交 `a5bc3b8`、`a1861bf`、`c8a1cde` · [velashell-docs PR #1](https://github.com/foxiexianmo/velashell-docs/pull/1)

## ✅ 验证

- Windows 10 x64、.NET 11 SDK。先完成 Debug 全量回归，12 个测试项目共 12,882 项，实际通过 12,603 项，失败 0 项，跳过 249 项，另有 30 项因环境条件提前返回。统计按项目取最后一次完整运行，AI 插件的四组测试互不重叠。
- 跳过项涉及 Docker、SSH 测试服务器、平台或文件系统条件、可选命令行工具、真实密钥链，以及会编译 Release 的三项跨平台发布检查。提前返回中有 29 项未启用 X11 互操作环境，1 项仅适用于 macOS 或 BSD。
- 首轮发现的管理员终端尺寸和重连设置迁移问题修复后均通过。中途出现的快速解锁、X11 主机名变更及 Windows 目录联接失败在完整复测中通过。锁屏探针测试改为核对当前会话的登录界面，随后宿主项目完整复跑通过。
- 回归结束后递增版本，按本机配置使用 `SignAssembly=false` 编译 win-x64 自包含 Release。构建 0 警告、0 错误。核对主程序、PluginHost、ElevatedPty 的版本及运行时文件，随附 AI 插件 DLL 和清单的 SHA-256 与构建输出一致。

## 🔗 相关变更

- [自 0.0.9-dev 以来的代码改动](https://github.com/foxiexianmo/VelaShell/compare/fcac3c72eeedce278039a8116b3fc7d77cf1d3ee...3eb686df5cb36c56955e8c896365e0c24fef7378)
- [配套文档改动](https://github.com/foxiexianmo/velashell-docs/compare/c1a77a846eb37b5f8bfdf0da1b3bcba02f05afae...c8a1cdeb45a3f8cae429b97b76967c24675fb398)
