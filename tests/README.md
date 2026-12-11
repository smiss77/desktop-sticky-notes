# 行为检查

检查使用隔离临时目录，不读取日常 DesktopStickyNotes 数据。需要 Windows 和 .NET 10 SDK。

```powershell
dotnet run --project tests/DesktopStickyNotes.StickyChecks -c Release
dotnet run --project tests/DesktopStickyNotes.PersistenceChecks -c Release
dotnet run --project tests/DesktopStickyNotes.ClipboardImageChecks -c Release
```

图片检查通过实际编辑器入口导入 PNG 和 Bitmap，验证透明、半透明与不透明黑色像素、PNG 优先读取、旧截图的透明通道兼容、单步撤销／重做，以及关闭后重新读取 LMDB 中的图片。补充图片格式时还检查原有文本、HTML、RTF 和自定义数据保持不变。默认不访问系统剪贴板，也不显示窗口。

图转文侧页回归：识别一张图片并修改结果，再拖入一张内容损坏的 PNG。检查原文件名和已校对文字仍可见、可编辑。用另一张带文字的有效图片覆盖损坏文件，点「重试」，应显示第二张图片的文件名和文字。将结果导入便签后，应能一步撤销。

PDF 侧页可使用 `fixtures/pdf-mixed.pdf` 手动试用。第 1、4 页可直接提取文字，第 2 页是扫描图，第 3 页为空白。首次遇到扫描页时选择跳过，应保留首尾两页的文字。启用 OCR 后可重新解析，再选中一段文字导入便签并撤销。

实际 Windows 剪贴板往返单独启用：

```powershell
dotnet run --project tests/DesktopStickyNotes.ClipboardImageChecks -c Release -- --clipboard
```

此模式会用合成图片替换当前系统剪贴板，须与其他剪贴板操作串行执行。它调用产品复制入口，检查方法返回后 PNG 和 Bitmap 仍可读取，并确认写入进程退出后 PNG 像素仍完整。
