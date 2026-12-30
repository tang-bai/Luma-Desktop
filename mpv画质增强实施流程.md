# Luma Desktop · Windows 版 mpv 画质增强实施流程

## 1. 开发范围

Windows 版统一使用 libmpv，沿用 gpu-next、D3D11 和 hwdec=auto-safe。保留现有播放、续播、从头播放和离线播放入口。播放器内增加「画质增强」菜单，默认原画，可选 Anime4K A/B/C 或 FSR 1.0。

## 2. APK 参考与待核实项

参考仓库根目录 Yamby-v2.1.2.5-arm64-v8a-release.apk 的静态检查结果。以下预设为桌面端候选设计，实际效果需在 Windows 上验证。

- classes.dex 中存在 DISABLE、MODE_A、MODE_B、MODE_C、FSR_1 及着色器文件名。
- assets/a4k/ 有 8 个 Anime4K 文件和 FSR.glsl。后者标注 FSR v1.0.2，使用 LUMA、EASU 和 RCAS，EASU 条件为输出面积大于输入亮度平面面积，单轴最多放大到输入的两倍。

## 3. 画质增强流程

播放设置或播放器画质菜单 → 获取内核能力及实际视频显示区域 → 选择单一模式 → 应用增强 → 验证渲染 → 更新状态。分别保存用户选择、当前生效模式和未生效原因。首版关闭、Anime4K 各档、FSR 互斥。切换画质不重建网络会话，不改播放进度。

### mpv

1. 从授权来源锁定着色器版本，保存许可和校验值。随安装包发布资源，从程序目录解析绝对路径，校验完整后启用。
2. 验证当前视频输出和硬解路径能执行自定义 GLSL。按顺序一次替换 glsl-shaders 列表，关闭时恢复进入增强前的列表。保留其他用户着色器，重复选择不能叠加。检查异步命令结果、着色器编译日志和实际渲染耗时。
3. 以下为按上游模式设计的候选配置。文件名省略 Anime4K_ 和 .glsl。原包三档初始化指令中出现相同的文件名集合，未确认差异。Soft 和 Denoise 仅确认随包提供，不能据此认定原包 B/C 使用了它们。

| 模式 | 候选处理顺序 |
|---|---|
| A 修复 | Clamp_Highlights → Restore_CNN_M → Upscale_CNN_x2_M → 公共末段 |
| B 柔和修复 | Clamp_Highlights → Restore_CNN_Soft_M → Upscale_CNN_x2_M → 公共末段 |
| C 降噪放大 | Clamp_Highlights → Upscale_Denoise_CNN_x2_M → 公共末段 |
| FSR 1.0 | 单独使用 FSR.glsl，先 EASU 放大，再 RCAS 锐化 |

公共末段依次为 AutoDownscalePre_x2、AutoDownscalePre_x4、Upscale_CNN_x2_S。各阶段是否执行取决于着色器条件。需要严格对齐原包时，先获取原版调用顺序再冻结预设。

### 失败处理

FSR 没有放大需求时显示「当前分辨率无需放大」。对未验证的 HDR、受保护内容或不兼容的 GPU 路径，禁用对应增强并说明原因。着色器失败先撤销增强，必要时用同一内核原画续播。解码失败时沿用现有播放错误处理流程。字幕、弹幕和控件在增强后叠加，烧录字幕随原画处理。

## 4. 当前 Windows 工程改动顺序

| 顺序 | 位置 | 交付和检查 |
|---|---|---|
| 1 | src/Luma.csproj、build.ps1 | 发布授权 GLSL 和许可文件，验证安装后及中文、空格路径下的读取 |
| 2 | 新增预设表和模式解析逻辑 | 输出有序路径列表，覆盖缺文件、关闭、重复选择、无需放大等测试 |
| 3 | src/Mpv.cs | 复用已有 gpu-next、d3d11 和 auto-safe。为画质命令分配独立请求编号，在 Poll 中处理异步回复及日志。现有 Send 只检查提交结果 |
| 4 | src/Player.cs | 在 PlayerDialog 内加入画质菜单，视频参数可用时应用，换集、重连、全屏和窗口变化时重新评估。保留 Play 的单实例保护 |
| 5 | src/Library.cs、src/Poster.cs、src/DownloadPage.cs | 核对详情、海报及离线入口都进入同一播放流程，沿用从头播放和续播语义 |
| 6 | tests、安装包 | 先跑已有播放、网络恢复和弹幕测试，再用真实 GPU 验收。audioOnlyTest 使用空视频输出，无法证明着色器生效 |

## 5. 分阶段验收

- P0 原版基线。记录设备、系统、GPU、素材、播放入口及各模式的同帧截图，确认哪些差异属于产品新设计。
- P1 播放回归。验证在线直放、转码、离线、续播、从头播放和下一集。切换画质时保持进度、音轨和字幕，确认服务器无重复会话。
- P2 mpv 增强。用 480p 动画、720p 真人、1080p 同尺寸和 4K 素材分别测试各档，检查渲染统计及同帧放大细节。关闭后恢复基线，连续切换 20 次无叠加、黑屏、音画错位。
- P3 稳定性。模拟资源缺失、编译失败和弱 GPU。每档连续播放 10 分钟，记录首帧时间、掉帧率、内存和温度，与关闭增强的同设备结果比较。建议首轮目标为稳定播放段掉帧率低于 1%。按目标设备实测调整。

## 技术依据

- mpv Reference Manual，glsl-shaders、change-list、blend-subtitles
- bloc97/Anime4K，GLSL Instructions 和 Advanced Usage Instructions
- AMD GPUOpen，FidelityFX Super Resolution 1，EASU 与 RCAS

