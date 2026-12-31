本次更新让 Windows 用户可以拖出仍在追加内容的远端文件，也更容易分辨上传映射中同名的目录。

## ✨ 重点更新

- **拖出正在写入的日志**。在 Windows 桌面或资源管理器中放下文件时，按拖动准备阶段记录的长度逐个复制。适用于大小已知的普通文件，不限扩展名。日志从 4 KB 增长到 6 KB 时，这一次保存前 4 KB。再次拖动可获取后续内容。
  - `549d2b80` · [代码 PR #1](https://github.com/foxiexianmo/VelaShell/pull/1)

## 🖥️ 上传目录映射

- **同名目录显示一级父目录**。同一连接中的多个 `lib` 会显示成 `ProjectA/lib`、`ProjectB/lib`。如果父目录也同名，悬停可看完整路径。删除重复项后，唯一的目录恢复短名称。
  - `2da2e48e` · [代码 PR #1](https://github.com/foxiexianmo/VelaShell/pull/1)

## 🐛 修复与稳定性

- **文件追加导致整批拖出失败**。修复源文件增长时提示「远端文件在准备后发生变化」并引发资源管理器读取错误的问题。检测到文件变短、长度不变但修改时间变化，或未读够约定字节时，仍会停止交付。若写入程序还会修改已有内容，请等它写完后再拖出。
  - `549d2b80` · [代码 PR #1](https://github.com/foxiexianmo/VelaShell/pull/1)

## ⚠️ 升级说明 / 不兼容变更

- 无需迁移配置。开启全局 sudo 后，Windows 外拖遇到 SFTP 读取权限拒绝时，提权读取需要服务器提供 `head -c` 来限制读取长度。
  - `549d2b80` · [代码 PR #1](https://github.com/foxiexianmo/VelaShell/pull/1)

## 📚 文档与生态

- 更新中英文手册、交互规格和设置审计。
  - `0ee3745`、`9455383` · [velashell-docs PR #1](https://github.com/foxiexianmo/velashell-docs/pull/1)

## ✅ 验证

- Windows .NET 11 Debug 定向测试 358 项通过，0 失败、0 跳过。覆盖真实 Windows Shell 文件夹接收、FTP 环回、模拟持续追加、限长读取、续传和目录映射。WSL 普通账号实测限长读取的二进制内容。
- 远端 SSH 和提权使用测试替身。未连接用户服务器，未实际传输超过 4 GB 的文件。本次按定向验证范围未运行全量回归或 Release 构建。

## 🔗 相关变更

- [自 0.0.12-dev 以来的代码改动](https://github.com/foxiexianmo/VelaShell/compare/263d9d51bbe274e5d580de97ea97abe746126a0c...549d2b809721de932bedb7e8529c651d4aed4245)
- [配套文档改动](https://github.com/foxiexianmo/velashell-docs/compare/309254aa277610347c7ac9385f46c133a24297ff...9455383fad2654bfec30c8c2b6f51dfe52ed4bcf)
