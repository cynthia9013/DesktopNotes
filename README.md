# 桌面便笺

一款 Windows 11 桌面便笺，用时间整理工作、学习和生活事项。

- **今日总览与专注**　按日期浏览待办。专注小窗只显示今天最靠前的两条。
- **分类与记录**　支持分类筛选、插图、加粗、黄底、关键词搜索和完成记录。
- **安排与打卡**　可设日期、时间、每日重复和到点提醒。
- **桌面操作**　支持 Win+D、拖动吸附、隐藏到任务栏通知区以及调色。
- **数据管理**　支持撤销完成、恢复最近删除的分类，以及 ZIP 备份和恢复。

## 构建 Windows 版

在 64 位 Windows 11 上，从仓库目录用 PowerShell 运行：

```powershell
.\build.ps1 -Check
```

构建产物在 `dist`。打开 `DesktopNotes.exe` 即可使用。复制或分发时，将 `Fonts` 文件夹与程序放在一起。程序运行时使用当前用户的本地应用数据目录，兼容现有桌面便笺的数据。

## 修改代码

- `src/DesktopNotes.cs` 包含应用逻辑和窗口行为。
- `src/Note.xaml` 包含便笺窗口布局。
- `assets/Fonts` 包含随应用提供的 Noto Serif SC 字体及其 SIL Open Font License。

Windows 版使用 WPF 和 Windows 桌面接口。macOS 使用独立的 SwiftUI 原型，参见 [macOS 构建说明](macOS/README.md)。
