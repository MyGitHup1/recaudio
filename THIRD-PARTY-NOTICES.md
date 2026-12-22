# Third-Party Notices / 第三方组件许可说明

本项目的发布包中包含以下第三方组件，其版权与许可归各自所有者所有，不受本仓库 MIT License 约束：

## FFmpeg (ffmpeg.exe)

- 版本：n7.1.1（精简定制版，仅启用本项目所需的采集/编码/混音模块）
- 许可：**GNU General Public License v3.0 (GPLv3)**
- 说明：该构建启用了 `--enable-gpl --enable-version3` 并链接了 `libx264`（GPL），因此整体以 GPLv3 分发。它以独立可执行文件的形式随发布包提供，由本程序通过命令行调用，与本项目本体（MIT）相互独立。
- 源码与许可全文：https://ffmpeg.org/legal.html 、https://www.gnu.org/licenses/gpl-3.0.html
- 对应源码获取：本项目构建工作流（`.github/workflows/main.yml`）的注释中保留了完整的编译配置与版本信息，可据此从 FFmpeg 官方源码重建等效二进制。

## NAudio

- 版本：2.2.1（作为 NuGet 包引用，构建时静态链接进程序）
- 许可：**MIT License**
- 项目地址：https://github.com/naudio/NAudio

---

本项目自身代码采用 MIT License，详见 `LICENSE` 文件。
