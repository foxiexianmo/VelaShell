本次更新支持直接查看大型远程日志的末尾，改进终端工具布局、命令历史和文件传输。

## ✨ 重点更新

- **双击查看大文件末尾**。在「文件传输 → 远程编辑」中将双击方式设为内置编辑器，或直接右键选择「打开」。超过 5 MiB 的文本文件默认显示末尾 512 KiB，并定位到最新一行。
  - 需要更多上下文时，点「查看最近 5 MiB」。展开期间可手动刷新，返回 512 KiB 后恢复原来的自动刷新设置。查找、复制和行号仅针对预览片段。
  - 预览只读，不能替换、保存或上传。SFTP 支持定位读取，FTP/FTPS 需要服务器支持按偏移读取。无法定位或检测到二进制内容时提示下载到本地查看。
  - `57dda4aa` · [代码 PR #1](https://github.com/foxiexianmo/VelaShell/pull/1)

## 🖥️ 终端与工具窗口

- **切换终端时保留工具布局**。可在离线时打开工具，连接后随活动终端更新内容。狭窄窗口中工具内容可双向滚动，功能栏自动换行。默认界面字号为 12，终端正文仍单独设置。会话标签和停靠标题高度一致，传输和命令历史工具栏更紧凑。
  - `ce326153`、`592dada7`、`087de6e9`、`d6086082` · [代码 PR #1](https://github.com/foxiexianmo/VelaShell/pull/1)
- **按连接浏览命令历史**。左侧连接树配合合并后的工具栏筛选记录。命令历史、文件列表等表格可拖动表头分隔线调整列宽，双击适配内容，列宽保存在本机。
  - `92e7f8fc`、`8a9d95d9` · [代码 PR #1](https://github.com/foxiexianmo/VelaShell/pull/1)

## 🔐 安全与隐私

- **保护编辑中的内容**。自动刷新时若文件增长超过 5 MiB，未修改的窗口转为只读预览。有未保存修改时保留编辑内容并停止刷新。日志轮转后预览仍保持只读。
  - `57dda4aa` · [代码 PR #1](https://github.com/foxiexianmo/VelaShell/pull/1)

## 🛠️ 修复与稳定性

- **Windows 外拖文件**。修复拖出窄文件栏时误触发远端复制的问题。能确认资源管理器或桌面落点时，重名可选择覆盖或自动编号。仅在普通读取被拒、已启用全局 sudo 且可核实源文件时尝试非交互只读回退。
  - `94db674a` · [代码 PR #1](https://github.com/foxiexianmo/VelaShell/pull/1)

## 📚 文档与生态

- 更新中英文用户手册及交互规格。保留 VS Code 本机 Release 构建入口，调整并行编译与还原缓存，提供独立分析检查任务。
  - `42316ed4`、`57dda4aa` · [代码 PR #1](https://github.com/foxiexianmo/VelaShell/pull/1)
  - `9069ca8`、`b1bd25e` · [velashell-docs PR #1](https://github.com/foxiexianmo/velashell-docs/pull/1)

## ✅ 验证

- Windows .NET 11 Debug 大文件预览相关定向检查共 323 项通过，0 项失败。1 项临时目录清理测试排除 Windows，按条件跳过。
- 五种界面语言、深浅主题、100% 至 200% 缩放下检查只读预览。模拟 100 MiB 和 9 GiB 文件，默认模式在流接口均读取 512 KiB 正文和 512 字节文件头。FTP 回环验证按偏移读取、截断及不支持 REST 的处理。
- 本次按工作区约定仅做定向 Debug 验证，未运行全量回归、Release 构建、实际远程服务器或其他操作系统测试。

## 🔗 相关变更

- [自 0.0.10-dev 以来的代码改动](https://github.com/foxiexianmo/VelaShell/compare/3b456678c356257c494def6587f423579f7a1b5b...57dda4aa5baacfbcac08b198863c6de14d969008)
- [配套文档改动](https://github.com/foxiexianmo/velashell-docs/compare/c8a1cdeb45a3f8cae429b97b76967c24675fb398...b1bd25e24174bfbf833158bd7eed2a733773b461)
