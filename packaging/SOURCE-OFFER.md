# Luma Desktop 对应源码说明与构建指南 / Source Code Offer & Build Guide

本文件随 Luma Desktop **1.5.4** 发行包提供，用于履行随附 `libmpv-2.dll`（含 GPLv3/LGPLv3 组件）在 GNU GPLv3 第 6 条下的对应源码（Corresponding Source）告知与获取义务。

---

## 一、二进制与对应源码版本清单

| 构件 | 来源 / 版本 | SHA-256 |
|---|---|---|
| `libmpv-2.dll` | `shinchiro/mpv-winbuild-cmake` Release `20261210` (`mpv-dev-x86_64-20261210-git-afd386480c.7z`) | `0CDEA144D82472C0FA7B74E6184D30CBEA123D2BCAD9F4F8DEC9BDED4FCCB62A` |
| 上游归档 `mpv.7z` | `https://github.com/shinchiro/mpv-winbuild-cmake/releases/download/20261210/mpv-dev-x86_64-20261210-git-afd386480c.7z` | `9F7CB0C52E4E1297AA5AB2E33FE59273B81646A8D93B9361042D8D4C875D3AF5` |
| mpv 核心 | `mpv v0.42.0-269-gafd386480` (`https://github.com/mpv-player/mpv/tree/afd386480c`) | 见上游仓库 |
| FFmpeg 媒体库 | `FFmpeg N-129782-ga08586ab6` (`https://github.com/FFmpeg/FFmpeg/tree/a08586ab6`) | 见上游仓库 |
| libass 字幕引擎 | `libass 0.17.x`（API 版本号 `24137728` / `0x01704000`，`https://github.com/libass/libass`） | 见上游仓库 |
| 交叉编译配方与补丁 | `https://github.com/shinchiro/mpv-winbuild-cmake/tree/20261210` | 见上游仓库 |
| Luma Desktop 源码 | 配套发行文件 `Luma-1.5.4-source.zip` | 见 `SHA256SUMS.txt` |

### `libmpv-2.dll` 实际编译配置（`mpv-configuration`）

```text
-Dprefix=/__w/mpv-winbuild-cmake/mpv-winbuild-cmake/build_x86_64/x86_64-w64-mingw32
-Dlibdir=/__w/mpv-winbuild-cmake/mpv-winbuild-cmake/build_x86_64/x86_64-w64-mingw32/lib
-Ddefault_library=shared -Dprefer_static=true -Ddebug=true -Db_ndebug=true
-Doptimization=3 -Db_lto=true -Db_lto_mode=thin -Dlibmpv=true -Dpdf-build=enabled
-Dlua=enabled -Djavascript=enabled -Dsdl2-gamepad=enabled -Dlibarchive=enabled
-Dlibbluray=enabled -Ddvdnav=enabled -Duchardet=enabled -Drubberband=enabled
-Dlcms2=enabled -Dopenal=enabled -Dspirv-cross=enabled -Dvulkan=enabled
-Dvapoursynth=enabled -Dsubrandr=enabled -Dsixel=enabled -Dgl=enabled
-Degl-angle=enabled -Dlibcurl=enabled -Dc_args=-Wno-error=int-conversion
```

---

## 二、GPLv3 第 6(b) 条对应源码书面要约 / Written Offer

自您收到本 Luma Desktop **1.5.4** 二进制发行包之日起至少 **三年（3 years）** 内，任何持有本发行包的接收者均可向本发行包的实际分发者索取本发行包中随附的 `libmpv-2.dll`（及其静态链接的所有受 GPL/LGPL 约束的依赖库）所对应的完整机器可读源码、补丁与构建脚本。

- 对小范围直接分享的接收者，分发者将同时随附或按要求通过网盘/离线介质提供对应源码归档（不收取超过物理拷贝与传输成本的费用）。
- 公开上游版本标签与构建配方见上方表格；向第三方公开再分发前，建议分发者自行镜像并归档对应日期的 `shinchiro/mpv-winbuild-cmake`、`mpv`、`FFmpeg` 及所有静态依赖源码包，以确保三年有效期内不受上游变更或下线影响。

*Written Offer (EN): For at least three (3) years from the date you received this Luma Desktop 1.5.4 binary release, the distributor who provided this package offers to supply, upon request and at no more than the reasonable cost of physically performing source distribution, a complete machine-readable copy of the corresponding source code, patches, and build scripts for the bundled `libmpv-2.dll` and its statically linked copyleft dependencies, in accordance with GNU GPL v3 Section 6(b).*

---

## 三、从源码重新构建步骤

### 1. 重新构建 Luma Desktop

解压 `Luma-1.5.4-source.zip` 后，在 Windows x64 环境运行（需要 PowerShell 7、`curl.exe`、`tar.exe`）：

```powershell
pwsh -File .\build.ps1
```

脚本会在 `.tools/` 下载并校验固定 SHA-256 的 .NET 10 SDK、Inno Setup 6.7.3、7zr 26.04 与 `mpv.7z`，通过 `--locked-mode` 还原 NuGet 依赖，生成 `dist/` 下的安装包、便携 ZIP、源码 ZIP 与 `SHA256SUMS.txt`。

### 2. 重新构建并替换 `libmpv-2.dll`

1. 在 Linux（或 WSL2 Ubuntu）环境中克隆 `shinchiro/mpv-winbuild-cmake` 并检出标签 `20261210`：
   ```bash
   git clone --branch 20261210 --depth 1 https://github.com/shinchiro/mpv-winbuild-cmake.git
   cd mpv-winbuild-cmake
   cmake -DTARGET_ARCH=x86_64-w64-mingw32 -DGCC_ARCH=x86-64 -B build -G Ninja
   cmake --build build --target mpv
   ```
2. 如需仅使用 LGPL 组件或更换 FFmpeg/libass 编译选项，可在 `mpv-winbuild-cmake` 配方中调整对应参数后重新编译。
3. 将新生成的 `libmpv-2.dll` 直接覆盖安装目录（默认 `%LOCALAPPDATA%\Programs\Luma Desktop\libmpv-2.dll`）或便携包解压目录中的同名文件即可。应用通过动态链接调用 `libmpv-2.dll`，无需重新编译 `Luma.exe`。
