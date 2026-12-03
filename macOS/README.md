# macOS 便笺原型

运行条件为 macOS 13 或更新版本，以及提供 Swift 5.9 或更新版本的 Xcode。

在 macOS 终端，从仓库根目录运行：

```sh
cd macOS
sh build-app.sh
```

脚本会先运行数据测试，再生成 `dist/DesktopNotes.app`，供当前 Mac 本机试用。也可以用 `swift run DesktopNotesMac` 直接启动开发版本。

初次打开会显示三个使用步骤。可跳过，之后点总览右上角的问号重看。

原型包括分类、快速记事、日期与时间、每日重复、今日总览、专注小窗和完成清单。数据保存在本机的 Application Support/DesktopNotesMac/notes.json。Windows 数据迁移、图片和格式化、系统提醒以及桌面贴边行为属于后续移植工作。
