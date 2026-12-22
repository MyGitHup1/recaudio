# Third-Party Notices / 第三方组件许可说明

本项目的发布包中包含以下第三方组件，其版权与许可归各自所有者所有，不受本仓库 MIT License 约束。

## FFmpeg (ffmpeg.exe)

- **版本**：n7.1.1（FFmpeg 官方源码 `n7.1.1` 标签，精简定制编译）
- **许可**：**GNU General Public License v3.0 (GPLv3)**，许可证全文见本仓库 `LICENSE-FFMPEG-GPLv3.txt` 及 https://www.gnu.org/licenses/gpl-3.0.html
- **启用 GPL 组件的原因**：编译时启用了 `--enable-gpl --enable-version3` 并链接了 `libx264`（GPLv2+），因此该二进制整体以 GPLv3 分发。`ffmpeg.exe` 以独立可执行文件形式随发布包提供，由本程序通过命令行调用，与本程序本体（MIT）相互独立。

### 准确编译配置

```sh
git clone --depth 1 https://git.videolan.org/git/ffmpeg/nv-codec-headers.git
make -C nv-codec-headers install PREFIX=/mingw64
git clone --depth 1 --branch n7.1.1 https://github.com/FFmpeg/FFmpeg.git ffmpeg-src
cd ffmpeg-src
./configure \
  --arch=x86_64 \
  --enable-gpl \
  --enable-version3 \
  --enable-static \
  --disable-shared \
  --disable-autodetect \
  --disable-w32threads \
  --disable-doc \
  --disable-ffplay \
  --disable-ffprobe \
  --disable-network \
  --disable-postproc \
  --disable-everything \
  --enable-ffmpeg \
  --enable-libx264 \
  --enable-ffnvcodec \
  --enable-nvenc \
  --enable-swscale \
  --enable-swresample \
  --extra-ldflags="-static -static-libgcc -static-libstdc++ -lwinmm" \
  --pkg-config-flags="--static" \
  --enable-indev=gdigrab \
  --enable-protocol=file,pipe \
  --enable-demuxer=wav,mov \
  --enable-muxer=mp4,wav \
  --enable-decoder=pcm_s16le,pcm_f32le,pcm_s24le \
  --enable-encoder=libx264,h264_nvenc,hevc_nvenc,aac,pcm_s16le \
  --enable-parser=h264,hevc,aac \
  --enable-bsf=h264_mp4toannexb,hevc_mp4toannexb,aac_adtstoasc,extract_extradata \
  --enable-filter=aresample,aformat,amix,format,anull,scale,fps
make -j$(nproc)
```

编译环境：Windows（MSYS2 / MINGW64），gcc 16.2.0，`libx264` 由 `mingw-w64-x86_64-libx264` 提供，`nv-codec-headers` 为最新版。

### GPLv3 分发义务与源码获取

依据 GPLv3 第 6 节，分发该 GPL 二进制时需随附许可证副本并提供「对应源码（Corresponding Source）」。本项目通过以下方式满足：

- 随仓库/发布包提供本文件与 `LICENSE-FFMPEG-GPLv3.txt`（GPLv3 全文）。
- 上方给出**完整的精确编译配置、版本标签与依赖获取方式**，任何接收者都可据此从 FFmpeg 官方源码（`https://github.com/FFmpeg/FFmpeg.git` 的 `n7.1.1` 标签）重建出等价的 `ffmpeg.exe`；如需完整对应源码归档，可通过仓库 issue 向维护者索取。
- FFmpeg 官方法律与源码信息：https://ffmpeg.org/legal.html

## NAudio

- 版本：2.2.1（作为 NuGet 包引用，构建时链接进程序）
- 许可：**MIT License**
- 项目地址：https://github.com/naudio/NAudio

---

本项目自身代码采用 MIT License，详见 `LICENSE` 文件。
