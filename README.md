# 手机同屏 PhoneStage

手机同屏是一个 Windows 演示工具。它把多台安卓设备的 ScreenStream 画面和已打开的投屏窗口排在一个演示窗口里。每路可以设置角色名和标签颜色，调整顺序后可按 F11 全屏。

仓库也提供面向安卓手机的 macOS 版，支持在独立演示窗口中展示多路 ScreenStream 和 scrcpy 画面。

- [产品页和使用指南](https://sjtp.msfpswlai.cn/)
- [下载 Windows 桌面安装版](https://downloads.msfpswlai.cn/phone-stage/latest/PhoneStage-Desktop-Setup.exe)
- [GitHub 发布页](https://github.com/yinzhenCoder/phone-stage/releases/latest)

## 快速开始

1. 在 Windows 上运行桌面安装版，或解压便携版后打开 `PhoneStage.exe`。
2. 让安卓手机和电脑连接同一局域网。在手机的 ScreenStream 中选择局域网模式，开始共享。
3. 将手机显示的观看地址填入手机同屏，点击「快速新增」。勾选要展示的画面后，打开演示窗口。

需要首次安装 ScreenStream 时，可开启手机的 USB 调试，接上电脑后点击「USB 快速安装 ScreenStream」。也可以在软件里打开 APK 的位置并手动安装。iPhone 可先通过外部工具投到电脑，再从「选择其他窗口」加入演示。

## 本地构建

在 64 位 Windows PowerShell 中运行：

```powershell
.\build.ps1
```

构建使用 Windows 的 .NET Framework 编译器，输出 `bin/PhoneStage.exe`。生成安装包还需要 WiX 3、NSIS 3、Android Platform-Tools 37.0.1 和 ScreenStream 4.5.2 的原版 F-Droid APK：

```powershell
.\installer\build-installer.ps1 -Apk <APK 路径> -WixDirectory <WiX 目录> -AdbDirectory <Platform-Tools 目录> -NsisCompiler <makensis 路径>
```

安装包附带 [ScreenStream](https://github.com/dkrivoruchko/ScreenStream) 的 MIT 许可证和 [Android Platform-Tools](https://developer.android.com/tools/releases/platform-tools) 的版权说明。

## macOS 版

需要 macOS 13 或更新版本。在 Mac 上使用 Node.js 24，从仓库根目录运行以下命令。

```sh
cd macos
npm ci
npm start
```

1. 在安卓手机上开启 ScreenStream 的局域网共享。把观看地址加入列表。添加同一网段的手机时，也可只输入 IP 末位。
2. 勾选要显示的来源，设置角色标签、色卡、字号和顺序，然后打开演示窗口。点击「全屏」或按 Control–Command–F，按 Esc 退出。
3. USB 安装、识别手机 IP 和无线调试使用本机的 [ADB](https://developer.android.com/tools/releases/platform-tools)。手机操作在独立的 [scrcpy](https://github.com/Genymobile/scrcpy/blob/master/doc/macos.md) 窗口里进行。可展开「安卓调试投屏」选择工具位置。

选择 scrcpy 或浏览器窗口作为演示来源时，请在 macOS 的「隐私与安全性 → 屏幕与系统音频录制」授予权限。ScreenStream 可通过观看地址直接加入演示。有访问验证的直播可在浏览器里完成验证，然后加入观看窗口。

在 `macos` 目录中执行 `npm run build -- arm64` 可生成 Apple 芯片的应用，Intel Mac 用 `npm run build -- x64`。产物在 `bin/macos/PhoneStage-darwin-<架构>/PhoneStage.app`。可通过 `PHONE_STAGE_APK` 指定原版 ScreenStream 4.5.2 APK 随包分发。开发包在 Mac 上验证后，可按发布流程签名和公证。

## 构建产品文档

使用 Node.js 24 或更高版本。VitePress 默认从 `sjtp.msfpswlai.cn` 的根路径提供站点。

```sh
npm ci
npm run docs:build
```

生成的静态文件在 `docs/.vitepress/dist/`。

发布 GitHub Pages 时，设置 `PHONE_STAGE_GITHUB_PAGES=1` 后运行同一构建命令。该构建使用 `/phone-stage/` 路径，下载按钮指向 GitHub Release。
