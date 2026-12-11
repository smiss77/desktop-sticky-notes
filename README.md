# 桌面便利贴

![桌面便利贴图标](assets/DesktopStickyNotes.svg)

桌面上的横线便签，可以随手记录文字、图片和文件。移动、调整大小或置顶便签时，旁边的工具页也能直接打开，不用离开正在写的内容。

[前往发行页下载 Windows x64 版](https://github.com/smiss77/desktop-sticky-notes/releases) · [反馈问题](https://github.com/smiss77/desktop-sticky-notes/issues)

## 功能

- **横线便签**：新建多张便签，移动、缩放和置顶显示。新便签默认 200% 缩放，可在工具栏快速调整。
- **图文混排**：在文字中插入图片，图片和前后文字可以排在同一行。图片或较大字号会撑开所在行。单击可放大预览，滚轮可缩放，拖动可移动；双击或右键菜单可打开原图。右键菜单还支持复制、删除图片和用画板编辑。
- **文件附件**　把文件拖进便签，或从附件工具页选择文件。点击附件名称即可打开。
- **文字格式**：支持加粗、斜体、下划线和字号调整，也可先选格式再输入。
- **计算器**　用通用键盘输入四则运算、括号和百分数，再点「将算式插入便签」保存算式与结果。也可以直接输入 `sqrt(9)` 或 `sin(30)` 等表达式，三角函数使用角度。
- **画板**：在旁侧画板涂画，保存后作为图片插入便签。
- **文件搜索**：用 Everything 按文件名查找文件并添加到便签。首次使用可在搜索页下载并配置 Everything；也可使用 Windows Search 的索引结果。
- **复制历史**：按复制时间保存文字、图片和文件路径，支持关键字搜索、切换时间顺序和单独复制。是否记录可在设置中调整，记录保存在本机。
- **常用软件**：把经常使用的程序或快捷方式加入列表，之后可从便签旁快速启动。
- **可调整工具栏**：在「更多」中选择工具、调整顺序，最多显示四项。
- **检查更新**：从系统托盘菜单手动检查新版，并打开对应版本页面。

图片转文字和 PDF 解析目前只显示功能示意，尚未实现。

## 下载与运行

打开公开发行页，在目标版本的「Assets」中选择一个 Windows x64 压缩包。[GitHub Releases](https://github.com/smiss77/desktop-sticky-notes/releases)

- **Portable 版（推荐）**　文件名以 `-win-x64-portable.zip` 结尾，自带 .NET 10 桌面运行时，适合直接解压使用。
- **轻量版**　文件名以 `-win-x64.zip` 结尾，下载体积更小，适合已安装 .NET 10 Desktop Runtime（x64）的电脑。

将整个压缩包解压到可写的文件夹，双击 `DesktopStickyNotes.exe` 启动。

升级时先从系统托盘退出应用，再把新版本解压到原来的程序目录，即可沿用便签、图片和附件。从早期版本升级后，请将旧快捷方式的目标改为 `DesktopStickyNotes.exe`。

## 项目来源

本项目基于 PaperTodo v3.40 的代码继续开发。PaperTodo 原作者为 snownico0722，相关许可证及第三方声明见 [LICENSE.md](LICENSE.md) 和 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。[原项目地址](https://github.com/snownico0722/PaperTodo)
