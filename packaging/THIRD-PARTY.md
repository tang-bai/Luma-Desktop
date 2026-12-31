# Luma Desktop 第三方依赖许可与分发说明

Luma Desktop 是面向 Windows 10 / 11 x64 的独立 Jellyfin 桌面客户端。

- **应用本体源代码**：采用 **MIT 许可**（见 `LICENSE`）。
- **预编译二进制发行包**（安装程序与便携版）：内含未修改的 `libmpv-2.dll`（按包含 GPL 组件构建），因此**完整二进制发行包整体遵循 GNU GPL v3**。
- **界面图标说明**：自 1.0.0 起，`src/Symbols.cs` 中全部界面与播放器矢量路径均已替换为标准 960 坐标系 Material Rounded 几何路径，不再保留任何来自第三方 APK 的图标路径，发行包与源码包均不含原 APK。

### 视频着色器

随包提供的 `assets/a4k` 取自项目参考包 v2.1.2.5 arm64 的同名目录，按原始字节保留。版本由目录内 SHA256SUMS.txt 逐文件锁定，完整许可声明保留在各 GLSL 文件头。

- bloc97 Anime4K v3.2 / v4.0，两个 AutoDownscalePre 文件采用 Unlicense，其余六个文件采用 MIT。上游 https://github.com/bloc97/Anime4K
- AMD FidelityFX Super Resolution v1.0.2，agyild 移植的 mpv 亮度平面版本，文件内含 AMD 许可。上游 https://github.com/GPUOpen-Effects/FidelityFX-FSR

### 内置字体

随包通过 AvaloniaResource 嵌入以下静态 TTF 字体（`src/assets/fonts/`）：

- **Inter 3.19**（Regular / Medium / SemiBold）：采用 **SIL Open Font License 1.1**，见 `licenses/Inter-OFL.txt`。上游 https://github.com/rsms/inter
- **MiSans**（Regular / Medium / Semibold）：小米科技有限责任公司发布，**允许个人与商业免费使用**，见 `licenses/MiSans-License.txt`。来源 `https://cdn.cnbj1.fds.api.mi-img.com/vipmlmodel/font/MiSans/MiSans.zip`

完整构建清单与二进制 SHA-256 见 `licenses/BUILD-MANIFEST.txt`；GPLv3 对应源码书面要约与可复现构建指南见 `SOURCE-OFFER.md`。

---

## 一、播放器核心（libmpv 及静态链接媒体栈）

应用通过动态链接调用未修改的 `libmpv-2.dll`，来源为 `shinchiro/mpv-winbuild-cmake` 标准 x86_64 构建：

- 归档文件：`mpv-dev-x86_64-20261210-git-afd386480c.7z`
- 归档 SHA-256：`9F7CB0C52E4E1297AA5AB2E33FE59273B81646A8D93B9361042D8D4C875D3AF5`
- `libmpv-2.dll` SHA-256：`0CDEA144D82472C0FA7B74E6184D30CBEA123D2BCAD9F4F8DEC9BDED4FCCB62A`
- `mpv-version`：`mpv v0.42.0-269-gafd386480`
- `ffmpeg-version`：`N-129782-ga08586ab6`
- `libass-version`：`24137728`（0.17.x）
- 上游发布：[shinchiro/mpv-winbuild-cmake 20261210](https://github.com/shinchiro/mpv-winbuild-cmake/releases/tag/20261210)

### 静态链接主要组件清单

下表列出该标准构建中启用并静态链接的核心开源组件及其许可类型与上游仓库：

| 组件 | 许可类型 | 随附许可文件 | 上游源码 |
|---|---|---|---|
| mpv | GPL-2.0+ / LGPL-2.1+ | `mpv-Copyright.txt`, `mpv-LICENSE.GPL.txt`, `mpv-LICENSE.LGPL.txt` | https://github.com/mpv-player/mpv/tree/afd386480c |
| FFmpeg | GPL-3.0 / LGPL-3.0 | `ffmpeg-LICENSE.md`, `ffmpeg-GPLv3.txt`, `ffmpeg-LGPLv3.txt` | https://github.com/FFmpeg/FFmpeg/tree/a08586ab6 |
| libass | ISC | `ISC.txt` | https://github.com/libass/libass |
| libplacebo | LGPL-2.1+ | `mpv-LICENSE.LGPL.txt` | https://code.videolan.org/videolan/libplacebo |
| dav1d | BSD-2-Clause | `BSD-2-Clause.txt` | https://code.videolan.org/videolan/dav1d |
| x264 | GPL-2.0+ | `mpv-LICENSE.GPL.txt` | https://code.videolan.org/videolan/x264 |
| x265 | GPL-2.0+ | `mpv-LICENSE.GPL.txt` | https://bitbucket.org/multicoreware/x265_git |
| FreeType | FTL / GPL-2.0+ | `mpv-LICENSE.GPL.txt` | https://gitlab.freedesktop.org/freetype/freetype |
| FriBidi | LGPL-2.1+ | `mpv-LICENSE.LGPL.txt` | https://github.com/fribidi/fribidi |
| HarfBuzz | MIT | `MIT.txt` | https://github.com/harfbuzz/harfbuzz |
| Little CMS 2 (lcms2) | MIT | `MIT.txt` | https://github.com/mm2/Little-CMS |
| libarchive | BSD-2-Clause | `BSD-2-Clause.txt` | https://github.com/libarchive/libarchive |
| libbluray | LGPL-2.1+ | `mpv-LICENSE.LGPL.txt` | https://code.videolan.org/videolan/libbluray |
| libdvdnav / libdvdread | GPL-2.0+ | `mpv-LICENSE.GPL.txt` | https://code.videolan.org/videolan/libdvdnav |
| libcurl | MIT/curl | `MIT.txt` | https://github.com/curl/curl |
| libjpeg-turbo (IJG) | BSD-3-Clause / IJG | `BSD-3-Clause.txt`, `IJG.txt` | https://github.com/libjpeg-turbo/libjpeg-turbo |
| LuaJIT | MIT | `MIT.txt` | https://github.com/LuaJIT/LuaJIT |
| MuJS | ISC | `ISC.txt` | https://github.com/ccxvii/mujs |
| OpenAL Soft | LGPL-2.0+ | `mpv-LICENSE.LGPL.txt` | https://github.com/kcat/openal-soft |
| Rubber Band | GPL-2.0+ | `mpv-LICENSE.GPL.txt` | https://github.com/breakfastquay/rubberband |
| SDL2 | zlib | `Zlib.txt` | https://github.com/libsdl-org/SDL |
| shaderc / SPIRV-Cross | Apache-2.0 / MIT | `Apache-2.0.txt`, `MIT.txt` | https://github.com/google/shaderc |
| uchardet | MPL-1.1 / GPL-2.0+ | `mpv-LICENSE.GPL.txt` | https://gitlab.freedesktop.org/uchardet/uchardet |
| VapourSynth | LGPL-2.1+ | `mpv-LICENSE.LGPL.txt` | https://github.com/vapoursynth/vapoursynth |
| Vulkan Loader | Apache-2.0 | `Apache-2.0.txt` | https://github.com/KhronosGroup/Vulkan-Loader |
| zimg | WTFPL / BSD | `BSD-3-Clause.txt` | https://github.com/sekrit-twc/zimg |
| zlib | zlib | `Zlib.txt` | https://github.com/madler/zlib |

> 注：完整静态链接库版本、构建补丁及额外传递依赖以 `shinchiro/mpv-winbuild-cmake` 标签 `20261210` 的实际配方文件为准。`libmpv-2.dll` 作为独立动态库放置在应用目录中，用户可按 `SOURCE-OFFER.md` 说明自行编译并替换兼容的 x64 版本。

---

## 二、界面框架、运行时与数据存储

全部运行时 NuGet 包及其精确版本、许可与下载链接由构建脚本自动写入 `licenses/NuGet.txt`：

| 组件 | 许可类型 | 随附声明 | 上游项目 |
|---|---|---|---|
| .NET 10 Runtime (`win-x64`) | MIT | `Microsoft.NETCore.App.Runtime.win-x64-LICENSE.TXT`, `...-THIRD-PARTY-NOTICES.TXT` | https://github.com/dotnet/dotnet |
| Avalonia UI (11.3.24) | MIT | `Avalonia.md` | https://github.com/AvaloniaUI/Avalonia |
| Avalonia.Angle.Windows.Natives | BSD-3-Clause / ANGLE | `Avalonia.Angle.Windows.Natives-LICENSE` | https://github.com/google/angle |
| SkiaSharp & HarfBuzzSharp | MIT | `SkiaSharp-LICENSE.txt`, `SkiaSharp-THIRD-PARTY-NOTICES.txt`, `HarfBuzzSharp-LICENSE.txt` | https://github.com/mono/SkiaSharp |
| MicroCom.Runtime | MIT | `MicroCom.txt` | https://github.com/kekekeks/MicroCom |
| Tmds.DBus.Protocol | MIT | `Tmds.txt` | https://github.com/tmds/Tmds.DBus |
| Microsoft.Data.Sqlite.Core | MIT | `MIT.txt` | https://github.com/dotnet/efcore |
| System.Security.Cryptography.ProtectedData | MIT | `System.Security.Cryptography.ProtectedData-THIRD-PARTY-NOTICES.TXT` | https://github.com/dotnet/runtime |
| SQLitePCLRaw (`bundle_winsqlite3`) | Apache-2.0 | `Apache-2.0.txt` | https://github.com/ericsink/SQLitePCL.raw |
| SQLite 引擎 | Windows 系统组件（`winsqlite3.dll`） | — | https://www.sqlite.org/ |

---

## 三、安装程序与构建工具

- **Inno Setup 6.7.3**（安装器制作工具）：见 `licenses/InnoSetup.txt`，项目主页 https://jrsoftware.org/。
- **简体中文安装语言文件** (`ChineseSimplified.isl`)：来自社区维护的 [jrsoftware/issrc Unofficial ChineseSimplified.isl](https://github.com/jrsoftware/issrc/blob/is-6_7_3/Files/Languages/Unofficial/ChineseSimplified.isl)。
- **仅构建期工具**（不随安装包或便携版分发）：.NET 10 SDK (`10.0.405`)、7zr (`26.04`)。

---

## 四、分发前核对清单

对外分享前请确认同时提供：

1. `Luma-1.5.4-win-x64-Setup.exe` 或 `Luma-1.5.4-win-x64-portable.zip`
2. 配套源码包 `Luma-1.5.4-source.zip`
3. 校验清单 `SHA256SUMS.txt`（及 `Luma-1.5.4-SHA256SUMS.txt`）
4. 包内完整的 `LICENSE`、`README.md`、`THIRD-PARTY.md`、`SOURCE-OFFER.md` 与 `licenses/` 目录
5. 如面向公众大规模分发，请同时托管 `shinchiro/mpv-winbuild-cmake` `20261210` 对应的全部上游源码归档以满足 GPLv3 持续提供要求。
