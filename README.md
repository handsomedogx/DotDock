# DotDock

DotDock 把常用应用和桌面文件收进 Windows 桌面上的一颗悬浮圆点。鼠标移上去，圆点展开成应用栏。停在中央，小桌面就会打开。移开鼠标，应用栏自动收回。

![DotDock 展开后的玻璃应用栏，鼠标悬停在浏览器图标上](docs/dock.png)

[快速开始](#快速开始) · [整理应用栏](#整理应用栏) · [小桌面](#小桌面) · [个性化设置](#个性化设置) · [常见问题](#常见问题) · [构建与测试](#构建与测试)

## 快速开始

**已有可执行文件**　在 Windows 11 x64 上双击 `DotDock.exe`。自包含版本无需安装 .NET SDK。首次启动时，圆点位于主屏幕任务栏上方。

**从源码运行**　安装 Git 和 .NET 11 SDK，在 PowerShell 中执行以下命令。

```powershell
git clone https://github.com/handsomedogx/DotDock.git
cd DotDock
dotnet run --project DotDock.csproj -c Release
```

| 想做什么 | 默认操作 |
| --- | --- |
| 启动应用 | 悬停圆点，移到应用图标上单击 |
| 浏览桌面文件 | 在展开后的中央圆点上悬停，或按住 Ctrl 单击圆点 |
| 隐藏或显示 Windows 桌面图标 | 单击圆点 |
| 移动整个 Dock | 拖动圆点，松手后自动保存位置 |
| 保持应用栏展开 | 右键圆点，勾选「固定展开」 |
| 关闭小桌面 | 按 Esc，或将鼠标移出面板和 Dock |
| 打开设置或退出 | 右键圆点、应用栏或系统托盘中的 DotDock 图标 |
| 找回圆点 | 单击托盘图标，或再次启动 DotDock，圆点会回到主屏底部中央 |

## 整理应用栏

默认提供文件资源管理器、浏览器、照片、音乐、记事本、终端和系统设置七个入口。可以在「设置 → 图标 → 内置图标」逐个开关或全部恢复。

- **添加**　从资源管理器拖入程序、快捷方式、文件或文件夹，看到蓝色空位后松手。支持多选，相同路径只保留一份。
- **排序**　拖动图标换位，按 Esc 取消。图标较多时用滚轮或两端箭头翻页，拖动时在边缘停留可自动滚动。
- **移除**　右键选择「从 Dock 移除」，或拖出应用栏，看到红色提示后松手。本次运行中可用「撤销移除」依次找回。
- **更换目标或图案**　在「设置 → 图标」中编辑名称、路径、大小和倒影。自定义图案支持 PNG、ICO、JPG 和 JPEG，单个文件不超过 16 MiB。请保留原图，图片不可用时会回退到默认图标。

**拖入 Dock 只保存路径，移除入口也会保留原文件。** 如果在其他程序中移动了原文件，请在图标设置中更新打开目标。

### 正在运行的应用

只想添加某个应用时，右键圆点，打开「正在运行的应用」，点击应用旁的「＋ 添加」。列表会合并同一程序的多个窗口，也会列出最小化窗口。后台服务和无法识别启动路径的应用不会列出。

也可以开启「设置 → 桌面 → 显示运行中的应用」。未固定的应用会临时出现在应用栏末尾，并带有蓝点。单击可切回窗口，右键选择「固定到 Dock」可永久保留。关闭最后一个窗口后，临时图标会消失。此功能默认关闭。

## 小桌面

即使隐藏了 Windows 桌面图标，仍可在小桌面中访问个人和公共桌面的内容。隐藏项目和系统项目不会列出。

<img src="docs/mini-desktop.png" width="512" alt="小桌面的分类栏和五列文件视图，使用测试目录中的示例文件">

将鼠标移到「全部」「文件夹」「应用」或「文件」即可筛选。用滚轮、触控板或滚动条浏览，单击打开项目。文件夹会在资源管理器中打开。悬停图标后点击「＋」可将项目固定到 Dock。

### 文件操作

**小桌面里的文件操作会影响原文件。** 在「全部」中把项目拖到高亮的文件夹上会移动原项目。按 Esc 或在空白处松手可取消。同名项目不会被覆盖，跨磁盘移动请使用资源管理器。

| 操作位置 | 可用功能 |
| --- | --- |
| 右键项目 | 打开、固定、复制、剪切、重命名、复制路径、定位、查看属性或打开「更多 Windows 选项」 |
| 右键文件夹 | 可直接粘贴到该文件夹 |
| 右键空白处或点击「…」 | 刷新、粘贴、新建文件夹或文本文档，按名称、类型或最近修改时间排序 |
| 右上角箭头 | 在资源管理器中打开当前目录 |

根目录下的新建和粘贴操作写入个人桌面。「移到回收站」需要确认，无法安全回收时会停止。在小桌面中重命名或拖入文件夹会同步更新已固定的路径。通过剪切粘贴或原生菜单移动后，可能需要手动更新路径。

小桌面获得焦点后，按 **F5** 刷新，**Ctrl + Shift + N** 新建文件夹，**Ctrl + V** 粘贴。图标获得焦点后，按 **Shift + F10** 打开菜单。按 **Esc** 可退出当前菜单或输入框。

## 个性化设置

右键圆点选择「DotDock 设置」，也可以运行 `DotDock.exe --settings`。应用栏里的齿轮打开的是 Windows 系统设置。

| 页面 | 可以调整的内容 |
| --- | --- |
| 外观 | 圆点配色和大小、Dock 缩放、玻璃不透明度、背景折射、倒影强度与间距 |
| 图标 | 名称、图案、打开目标、大小、倒影、顺序和内置入口 |
| 动效 | 悬停放大、开合速度、环绕星轨、待机刷新率、减少动态效果 |
| 交互 | 展开方向、角落扇形、开合延迟、名称提示、锁定位置、拖出移除 |
| 桌面 | 小桌面打开方式与等待时间、运行中的应用、全屏和最大化隐藏、开机自启 |

外观、动效和方向可以即时预览。点击「保存」应用更改，取消、关闭或按 Esc 可撤销本次设置。恢复默认会保留应用列表、顺序和圆点位置。

### 自动布局

圆点靠近左右边缘时纵向展开，靠近上下边缘或位于屏幕中间时横向展开。拖到四角会向屏幕内展开成 90° 扇形，每次最多显示 8 个图标。用滚轮或弧内箭头浏览其余项目，沿圆弧拖动即可排序。

在「交互」中关闭「角落扇形」可保留自动横竖切换。指定横向或纵向也会停用扇形。

## 常见问题

**最大化窗口后找不到圆点？**

默认情况下，当前显示器的前台应用全屏或最大化时，DotDock 会隐藏并暂停绘制和背景采样。还原窗口即可恢复。要在普通最大化窗口上继续使用，右键托盘图标，进入「DotDock 设置 → 桌面」，关闭「最大化时也隐藏」。总开关是「全屏时隐藏 Dock」。

**只想展开应用栏，不想自动打开小桌面？**

在「设置 → 桌面」中将小桌面打开方式改为「Ctrl + 单击」。也可以保留悬停打开，将等待时间从默认的 0 调高到最多 1200 毫秒。

**为什么玻璃背景在悬停时不再变化？**

为减少闪烁，悬停期间会复用展开时的背景，采样区域改变时再采样。固定展开后，移远鼠标即可恢复实时刷新。在「外观」中可关闭实时背景折射，或将玻璃不透明度设为 0% 来隐藏玻璃底板并停用采样。

## 配置与隐私

- 位置、偏好、图标路径和顺序保存在 `%LOCALAPPDATA%\DotDock\preferences.json`。背景折射只在内存中处理 Dock 下方的小块画面，采样画面不会写入磁盘或上传。
- 小桌面会在 Dock 展开时预读目录，图标仅缓存在本次运行的内存中。关闭面板或预加载后收起 Dock 会停止监听目录。
- 首次启动保留桌面图标的可见状态。正常退出时，DotDock 会恢复本次运行中由它隐藏的图标。若强制结束后图标仍隐藏，可重新运行并选择「显示桌面图标」。
- 开机自启默认关闭。启用并保存后，DotDock 会写入当前用户的 Windows 注册表启动项。移动或删除程序前请先关闭自启并保存，移动后可从新位置重新开启。

## 构建与测试

DotDock 使用 C# 和 WPF 绘制圆点、玻璃和图标动画，无需 WebView。以下命令在 Windows 上使用 .NET 11 SDK，从仓库根目录执行。

### 打包单文件

若正在运行 `dist` 中的版本，请先从托盘退出。以下命令生成自包含的 `dist\DotDock.exe`。

```powershell
dotnet publish DotDock.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true `
  -p:IncludeAllContentForSelfExtract=true -p:EnableSingleFileAnalyzer=false `
  -p:DebugType=None -o dist
```

为便于 WPF 加载 DirectWriteForwarder，首次运行时会解压运行库。打包时可能看到兼容模式警告 `NETSDK1244`。

### 运行检查

```powershell
dotnet run --project tools/Preview -c Release -- check
dotnet run --project tools/Preview -c Release -- hover lens
```

`check` 检查动效、拖放、设置、布局和自动收起。`hover lens` 在开启背景折射的窗口中检查圆点边缘、图标中心和图标边缘的悬停稳定性。

<details>
<summary>更多窗口检查、性能测试和预览视频生成命令</summary>

测试项目复用正式渲染器。默认检查展开、回收、动画折返、悬停、固定和边缘布局，并将静态预览写入 `artifacts`。实窗检查会短暂显示测试底板、圆点与菜单，使用独立的内存偏好，不会切换真实桌面图标或启动外部应用。

```powershell
dotnet run --project tools/Preview -c Release
dotnet run --project tools/Preview -c Release -- check
dotnet run --project tools/Preview -c Release -- window
dotnet run --project tools/Preview -c Release -- hover
dotnet run --project tools/Preview -c Release -- hover lens
dotnet run --project tools/Preview -c Release -- settings
dotnet run --project tools/Preview -c Release -- axis
dotnet run --project tools/Preview -c Release -- desktop
dotnet run --project tools/Preview -c Release -- menu
dotnet run --project tools/Preview -c Release -- fan video
dotnet run --project tools/Preview -c Release -- perf
dotnet run --project tools/Preview -c Release -- desktop-perf
dotnet run --project tools/Preview -c Release -- desktop-perf orb
```

`perf` 会用 11 个图标和模拟指针轨迹测试待机、展开收起、滑过图标和关闭折射后的表现。数据统计 WPF 绘制回调之间的时间，不能代替显示器实际呈现帧率。模拟指针不会移动系统鼠标。

执行 `dotnet run --project tools/Preview -c Release -- actual-visibility` 可验证全屏隐藏。程序会短暂打开一个独立的前台测试窗口，依次检查最大化、铺满工作区、无边框全屏和恢复小窗。按 Esc 可提前结束。

`desktop-perf` 使用 `desktop` 测试生成的 59 个样例。先让 Dock 展开，再模拟指针移入圆点，统计从处理输入到首屏 15 个图标已就绪的 WPF 绘制回调。共测试 7 次，分别报告首次耗时和后 6 次中位数。加上 `orb` 可从收起状态开始，单独观察 Dock 展开后还需等待多久。这些指标不包含面板淡入完成或显示器实际呈现时间。

生成拖拽和悬停动效视频需要 FFmpeg。拖拽预览直接将帧流交给 FFmpeg 编码。

```powershell
dotnet run --project tools/Preview -c Release -- edit video
dotnet run --project tools/Preview -c Release -- video
ffmpeg -framerate 60 -i 'artifacts/frames/%04d.png' -an -c:v libx264 -crf 15 -pix_fmt yuv420p -movflags +faststart dist/DotDock-preview.mp4
```

</details>
